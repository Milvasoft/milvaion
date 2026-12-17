using System.Collections.Concurrent;
using System.Threading.Channels;
using Fulow.Operator.Resources;

namespace Fulow.Operator.Kubernetes;

/// <summary>
/// Resources waiting to be reconciled. A resource queued again before it is taken is replaced by the newer copy, so
/// a burst of watch events for one resource is reconciled once.
/// </summary>
public sealed class WorkQueue
{
    private readonly ConcurrentDictionary<string, FulowResource> _pending = new(StringComparer.Ordinal);
    private readonly Channel<string> _keys = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>Resources waiting.</summary>
    public int Count => _pending.Count;

    /// <summary>Queues the resource, or replaces the copy that is waiting.</summary>
    public void Enqueue(FulowResource resource)
    {
        var key = KeyOf(resource);
        var added = false;

        _pending.AddOrUpdate(key, _ => { added = true; return resource; }, (_, _) => resource);

        if (added)
            _keys.Writer.TryWrite(key);
    }

    /// <summary>The next resource; waits while the queue is empty.</summary>
    public async Task<FulowResource> DequeueAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            var key = await _keys.Reader.ReadAsync(cancellationToken);

            if (_pending.TryRemove(key, out var resource))
                return resource;
        }
    }

    /// <summary>The next resource, or null when none is waiting.</summary>
    public FulowResource TryDequeue()
    {
        while (_keys.Reader.TryRead(out var key))
        {
            if (_pending.TryRemove(key, out var resource))
                return resource;
        }

        return null;
    }

    private static string KeyOf(FulowResource resource) => $"{resource.Kind.Kind}/{resource.Key}";
}
