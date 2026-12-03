using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using RabbitMQ.Client;

namespace Milvasoft.Milvaion.Sdk.Worker.ExternalScheduler;

/// <summary>
/// Sends one serialized external scheduler event to a queue.
/// </summary>
public interface IExternalEventTransport : IAsyncDisposable
{
    /// <summary>
    /// Publishes <paramref name="body"/> to <paramref name="queue"/>. Throws when the broker cannot be reached or does not confirm.
    /// </summary>
    Task PublishAsync(string queue, byte[] body, CancellationToken cancellationToken);
}

/// <summary>
/// RabbitMQ transport for external scheduler events. Every network step has a short timeout, so an unreachable broker
/// costs the background publisher a few seconds and never the caller.
/// </summary>
public sealed class RabbitMqExternalEventTransport(WorkerOptions workerOptions, IMilvaLogger logger) : IExternalEventTransport
{
    private readonly WorkerOptions _workerOptions = workerOptions;
    private readonly IMilvaLogger _logger = logger;
    private readonly TimeSpan _timeout = TimeSpan.FromSeconds(Math.Max(1, workerOptions.ExternalScheduler?.ConnectTimeoutSeconds ?? 3));
    private IConnection _connection;
    private IChannel _channel;

    /// <inheritdoc/>
    public async Task PublishAsync(string queue, byte[] body, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);

        try
        {
            await EnsureConnectionAsync(timeout.Token);

            await _channel.BasicPublishAsync(exchange: string.Empty,
                                             routingKey: queue,
                                             mandatory: false,
                                             basicProperties: new BasicProperties { Persistent = true },
                                             body: body,
                                             cancellationToken: timeout.Token);
        }
        catch
        {
            // A half-open connection would fail the next publish too; start from scratch next time.
            await ResetAsync();

            throw;
        }
    }

    private async Task EnsureConnectionAsync(CancellationToken cancellationToken)
    {
        if (_connection?.IsOpen == true && _channel?.IsOpen == true)
            return;

        await ResetAsync();

        var factory = new ConnectionFactory
        {
            HostName = _workerOptions.RabbitMQ.Host,
            Port = _workerOptions.RabbitMQ.Port,
            UserName = _workerOptions.RabbitMQ.Username,
            Password = _workerOptions.RabbitMQ.Password,
            VirtualHost = _workerOptions.RabbitMQ.VirtualHost,
            RequestedConnectionTimeout = _timeout,
            HandshakeContinuationTimeout = _timeout,
            ContinuationTimeout = _timeout,
            SocketReadTimeout = _timeout,
            SocketWriteTimeout = _timeout,

            // The publisher reconnects on its own schedule; the client's recovery would retry behind its back.
            AutomaticRecoveryEnabled = false,
            TopologyRecoveryEnabled = false
        };

        _connection = await factory.CreateConnectionAsync(cancellationToken);

        // With PublisherConfirms on (the default), BasicPublishAsync awaits the broker's ack.
        _channel = await _connection.CreateChannelAsync(_workerOptions.RabbitMQ.BuildChannelOptions(), cancellationToken);

        foreach (var queue in new[] { WorkerConstant.Queues.ExternalJobRegistration, WorkerConstant.Queues.ExternalJobOccurrence })
        {
            await _channel.QueueDeclareAsync(queue: queue,
                                             durable: true,
                                             exclusive: false,
                                             autoDelete: false,
                                             arguments: _workerOptions.RabbitMQ.BuildQueueArguments(),
                                             cancellationToken: cancellationToken);
        }

        _logger?.Information("Connected to RabbitMQ at {Host}:{Port} for external scheduler events", _workerOptions.RabbitMQ.Host, _workerOptions.RabbitMQ.Port);
    }

    private async Task ResetAsync()
    {
        var channel = _channel;
        var connection = _connection;

        _channel = null;
        _connection = null;

        try
        {
            if (channel != null)
                await channel.DisposeAsync();
        }
        catch
        {
            // Already broken.
        }

        try
        {
            if (connection != null)
                await connection.DisposeAsync();
        }
        catch
        {
            // Already broken.
        }
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync() => await ResetAsync();
}
