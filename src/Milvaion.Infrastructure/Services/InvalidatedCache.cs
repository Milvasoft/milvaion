using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Interfaces.Coordination;

namespace Milvaion.Infrastructure.Services;

/// <summary>
/// Keeps a value that is read from the database in memory. A change is announced to the other instances over
/// <see cref="ISignalBus"/>. The value also expires on its own, so an instance that missed the message catches up shortly afterwards.
/// </summary>
/// <param name="channel">Signal channel of the announcements.</param>
/// <param name="signals"></param>
/// <param name="logger"></param>
public abstract class InvalidatedCache<T>(string channel, ISignalBus signals, ILogger logger) : IHostedService where T : class
{
    private static readonly TimeSpan _maxAge = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _retryDelay = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _loadLock = new(1, 1);
    private volatile Entry _cached;
    private int _version;

    /// <summary>Logger.</summary>
    protected ILogger Logger => logger;

    /// <summary>Reads the value.</summary>
    protected abstract Task<T> LoadAsync(CancellationToken cancellationToken);

    /// <summary>Returns the value. While it cannot be reloaded, the last known one stays in effect.</summary>
    public async Task<T> GetAsync(CancellationToken cancellationToken = default)
    {
        var current = _cached;

        if (IsFresh(current))
            return current.Value;

        await _loadLock.WaitAsync(cancellationToken);

        try
        {
            var cached = _cached;

            if (IsFresh(cached))
                return cached.Value;

            // Read before loading: a change announced while the rows are being read makes the result stale again.
            var version = Volatile.Read(ref _version);

            try
            {
                var value = await LoadAsync(cancellationToken);

                _cached = new Entry(value, version, DateTime.UtcNow.Add(_maxAge));

                return value;
            }
            catch (Exception ex) when (cached is not null && ex is not OperationCanceledException)
            {
                logger.LogError(ex, "{Cache} could not be reloaded; the last known value stays in effect.", GetType().Name);

                _cached = cached with { Version = version, ExpiresAt = DateTime.UtcNow.Add(_retryDelay) };

                return cached.Value;
            }
        }
        finally
        {
            _loadLock.Release();
        }
    }

    /// <summary>Drops the value here and on the other instances.</summary>
    public async Task InvalidateAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _version);

        try
        {
            await signals.PublishAsync(channel, "reload", cancellationToken);
        }
        catch (Exception ex)
        {
            // The other instances catch up when their value expires.
            logger.LogWarning(ex, "Failed to announce a change on {Channel}.", channel);
        }
    }

    /// <inheritdoc/>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            // Also called after a lost connection: an announcement may have been missed.
            await signals.SubscribeAsync(channel, _ => Interlocked.Increment(ref _version), cancellationToken);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to subscribe to {Channel}.", channel);
        }
    }

    /// <inheritdoc/>
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private bool IsFresh(Entry entry) => entry is not null && entry.Version == Volatile.Read(ref _version) && DateTime.UtcNow < entry.ExpiresAt;

    private sealed record Entry(T Value, int Version, DateTime ExpiresAt);
}
