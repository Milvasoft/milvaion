using System.Threading.Channels;

namespace Milvaion.Infrastructure.Services.Triggers.Sources;

/// <summary>
/// Messages a source pushes (MQTT, core NATS, a WebSocket, a database's change stream) waiting to be received, with the
/// messages given back in front of them, in the order they were given back.
/// </summary>
/// <remarks>
/// Writers wait when it is full, so a source that cannot be slowed down otherwise (a replication stream) is slowed
/// down here; <paramref name="dropWhenFull"/> drops new messages instead, for sources that deliver at most once anyway.
/// </remarks>
/// <param name="capacity">Most messages kept.</param>
/// <param name="dropWhenFull">Whether a message that does not fit is dropped instead of waited for.</param>
internal sealed class PushBuffer(int capacity = 1000, bool dropWhenFull = false)
{
    private readonly Channel<QueueMessage> _channel = Channel.CreateBounded<QueueMessage>(new BoundedChannelOptions(capacity)
    {
        FullMode = dropWhenFull ? BoundedChannelFullMode.DropWrite : BoundedChannelFullMode.Wait,
        SingleReader = true,
    });

    private readonly LinkedList<QueueMessage> _returned = new();
    private readonly Lock _lock = new();

    /// <summary>
    /// Adds a message; waits while the buffer is full, unless it drops.
    /// </summary>
    public ValueTask WriteAsync(QueueMessage message, CancellationToken cancellationToken) => _channel.Writer.WriteAsync(message, cancellationToken);

    /// <summary>
    /// No more messages come; receiving ends with <paramref name="error"/> once the buffer is empty.
    /// </summary>
    public void Complete(Exception error = null) => _channel.Writer.TryComplete(error);

    /// <summary>
    /// Gives a message back: it is received again before the others. Messages given back together keep their order.
    /// </summary>
    public void GiveBack(QueueMessage message)
    {
        lock (_lock)
        {
            // Given back in the order they were received: each one goes after those given back since the last receive.
            _returned.AddLast(message);
        }
    }

    /// <summary>
    /// Up to <paramref name="max"/> messages; waits at most <paramref name="wait"/> for the first one.
    /// </summary>
    public async Task<IReadOnlyList<QueueMessage>> ReceiveAsync(int max, TimeSpan wait, CancellationToken cancellationToken)
    {
        var messages = new List<QueueMessage>();

        lock (_lock)
        {
            while (messages.Count < max && _returned.First is { } first)
            {
                messages.Add(first.Value);
                _returned.RemoveFirst();
            }
        }

        while (messages.Count < max && _channel.Reader.TryRead(out var ready))
            messages.Add(ready);

        if (messages.Count > 0)
            return messages;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(wait);

        try
        {
            if (!await _channel.Reader.WaitToReadAsync(timeout.Token))
                await _channel.Reader.Completion;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return messages;
        }

        while (messages.Count < max && _channel.Reader.TryRead(out var message))
            messages.Add(message);

        return messages;
    }
}
