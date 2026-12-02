namespace Milvaion.Application.Interfaces.Coordination;

/// <summary>
/// Fire-and-forget signals between API instances. A signal reaches whoever is subscribed at that moment; nothing is stored.
/// </summary>
public interface ISignalBus
{
    /// <summary>
    /// Publishes a short payload (below 8000 bytes) to a channel.
    /// </summary>
    Task PublishAsync(string channel, string payload, CancellationToken cancellationToken = default);

    /// <summary>
    /// Subscribes to a channel, including the signals this instance publishes. The handler must not block.
    /// </summary>
    /// <param name="channel">Channel name, at most 63 characters.</param>
    /// <param name="handler">
    /// Receives the payload, or null after a lost connection was restored: signals may have been missed in between.
    /// </param>
    /// <param name="cancellationToken">Cancellation token</param>
    /// <returns>Disposing it ends the subscription.</returns>
    Task<IAsyncDisposable> SubscribeAsync(string channel, Action<string> handler, CancellationToken cancellationToken = default);
}
