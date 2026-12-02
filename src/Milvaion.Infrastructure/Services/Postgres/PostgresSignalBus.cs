using Microsoft.Extensions.Logging;
using Milvaion.Application.Interfaces.Coordination;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;
using Npgsql;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// PostgreSQL <see cref="ISignalBus"/> on <c>LISTEN/NOTIFY</c>. All subscriptions share one connection, opened with the first one.
/// Needs a direct or session-pooled connection: a transaction-pooling proxy does not deliver notifications.
/// </summary>
public sealed class PostgresSignalBus(NpgsqlDataSource dataSource, ILoggerFactory loggerFactory) : ISignalBus, IAsyncDisposable, IDisposable
{
    private static readonly TimeSpan _subscribeTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _reconnectDelay = TimeSpan.FromSeconds(2);

    // How soon a new channel is picked up by the listening connection.
    private const int _waitMilliseconds = 500;

    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<PostgresSignalBus>();
    private readonly Lock _lock = new();
    private readonly Dictionary<string, Channel> _channels = [];
    private readonly CancellationTokenSource _stop = new();
    private Task _loop;

    /// <inheritdoc/>
    public Task PublishAsync(string channel, string payload, CancellationToken cancellationToken = default)
        => dataSource.ExecuteAsync("SELECT pg_notify(@channel, @payload)", cancellationToken, ("channel", channel), ("payload", payload));

    /// <inheritdoc/>
    public async Task<IAsyncDisposable> SubscribeAsync(string channel, Action<string> handler, CancellationToken cancellationToken = default)
    {
        Task listening;

        lock (_lock)
        {
            if (!_channels.TryGetValue(channel, out var entry))
                _channels[channel] = entry = new Channel();

            entry.Handlers = [.. entry.Handlers, handler];
            listening = entry.Listening.Task;

            _loop ??= Task.Run(ListenAsync, CancellationToken.None);
        }

        try
        {
            await listening.WaitAsync(_subscribeTimeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            _logger.Warning("Channel {Channel} is not listening yet. It starts as soon as the database answers.", channel);
        }

        return new Subscription(this, channel, handler);
    }

    private async Task ListenAsync()
    {
        var reconnected = false;

        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var connection = await dataSource.OpenConnectionAsync(_stop.Token);

                connection.Notification += (_, args) => Dispatch(args.Channel, args.Payload);

                var listened = new HashSet<string>(StringComparer.Ordinal);

                while (!_stop.IsCancellationRequested)
                {
                    List<KeyValuePair<string, Channel>> pending;

                    lock (_lock)
                        pending = [.. _channels.Where(c => !listened.Contains(c.Key))];

                    foreach (var (name, channel) in pending)
                    {
                        await using (var command = connection.Command($"LISTEN \"{name.Replace("\"", "\"\"")}\""))
                            await command.ExecuteNonQueryAsync(_stop.Token);

                        listened.Add(name);

                        if (!channel.Listening.TrySetResult() && reconnected)
                            Dispatch(name, null);
                    }

                    await connection.WaitAsync(_waitMilliseconds, _stop.Token);
                }
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.Warning(ex, "Lost the notification connection. Reconnecting.");
            }

            reconnected = true;

            try
            {
                await Task.Delay(_reconnectDelay, _stop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void Dispatch(string channel, string payload)
    {
        Action<string>[] handlers;

        lock (_lock)
            handlers = _channels.TryGetValue(channel, out var entry) ? entry.Handlers : [];

        foreach (var handler in handlers)
        {
            try
            {
                handler(payload);
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Signal handler of channel {Channel} failed", channel);
            }
        }
    }

    private void Remove(string channel, Action<string> handler)
    {
        lock (_lock)
        {
            // The channel stays listened to; without handlers its notifications are ignored.
            if (_channels.TryGetValue(channel, out var entry))
                entry.Handlers = [.. entry.Handlers.Where(h => h != handler)];
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_stop.IsCancellationRequested)
            return;

        await _stop.CancelAsync();

        if (_loop != null)
            await _loop.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }

    /// <inheritdoc/>
    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private sealed class Channel
    {
        public Action<string>[] Handlers { get; set; } = [];

        public TaskCompletionSource Listening { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class Subscription(PostgresSignalBus bus, string channel, Action<string> handler) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            bus.Remove(channel, handler);

            return ValueTask.CompletedTask;
        }
    }
}
