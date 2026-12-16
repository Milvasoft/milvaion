using System.Collections.Concurrent;
using System.Threading.Channels;
using Milvaion.Operator.Resources;

namespace Milvaion.Operator.Kubernetes;

/// <summary>
/// Resources waiting to be reconciled. A resource queued again before it is taken is replaced by the newer copy, so
/// a burst of watch events for one resource is reconciled once.
/// </summary>
public sealed class WorkQueue
{
    private readonly ConcurrentDictionary<string, MilvaionResource> _pending = new(StringComparer.Ordinal);
    private readonly Channel<string> _keys = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>Resources waiting.</summary>
    public int Count => _pending.Count;

    /// <summary>Queues the resource, or replaces the copy that is waiting.</summary>
    public void Enqueue(MilvaionResource resource)
    {
        var key = KeyOf(resource);
        var added = false;

        _pending.AddOrUpdate(key, _ => { added = true; return resource; }, (_, _) => resource);

        if (added)
            _keys.Writer.TryWrite(key);
    }

    /// <summary>The next resource; waits while the queue is empty.</summary>
    public async Task<MilvaionResource> DequeueAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var key = await _keys.Reader.ReadAsync(cancellationToken);

            if (_pending.TryRemove(key, out var resource))
                return resource;
        }
    }

    /// <summary>The next resource, or null when none is waiting.</summary>
    public MilvaionResource TryDequeue()
    {
        while (_keys.Reader.TryRead(out var key))
        {
            if (_pending.TryRemove(key, out var resource))
                return resource;
        }

        return null;
    }

    private static string KeyOf(MilvaionResource resource) => $"{resource.Kind.Kind}/{resource.Key}";
}
