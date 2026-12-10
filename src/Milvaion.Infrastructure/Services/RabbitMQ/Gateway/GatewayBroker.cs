using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Text;

namespace Milvaion.Infrastructure.Services.RabbitMQ.Gateway;

/// <summary>
/// A job message delivered to the gateway on behalf of a worker.
/// </summary>
/// <param name="DeliveryTag">Tag on the channel that received it.</param>
/// <param name="Queue">Queue it came from.</param>
/// <param name="Redelivered">Whether the broker delivered it before.</param>
/// <param name="Body">Message body (a copy).</param>
/// <param name="CorrelationId">The CorrelationId property.</param>
/// <param name="Headers">Headers, string values decoded.</param>
public sealed record GatewayDelivery(ulong DeliveryTag, string Queue, bool Redelivered, byte[] Body, string CorrelationId, IReadOnlyDictionary<string, object> Headers);

/// <summary>
/// What the RabbitMQ worker gateway needs of the broker. An interface so that the gateway can be tested without one.
/// </summary>
public interface IGatewayBroker
{
    /// <summary>
    /// Declares the exchanges, the dead letter queue and the worker's job queues with their bindings, exactly as a direct
    /// worker's job consumers do.
    /// </summary>
    Task DeclareJobQueuesAsync(IReadOnlyCollection<(string Queue, string RoutingPattern)> queues, CancellationToken cancellationToken);

    /// <summary>
    /// Publishes to the default exchange (a queue by name) or to another exchange.
    /// </summary>
    Task PublishAsync(string exchange, string routingKey, byte[] body, IDictionary<string, object> headers, string correlationId, CancellationToken cancellationToken);

    /// <summary>
    /// Opens the channel that holds one worker instance's unacknowledged jobs.
    /// </summary>
    Task<IGatewayBrokerChannel> OpenChannelAsync(Func<GatewayDelivery, Task> onDelivery, CancellationToken cancellationToken);
}

/// <summary>
/// The channel of one worker instance. Its unacknowledged messages go back to their queues when it closes.
/// </summary>
public interface IGatewayBrokerChannel : IAsyncDisposable
{
    /// <summary>Whether the channel is still open. A closed channel's deliveries have gone back to their queues.</summary>
    bool IsOpen { get; }

    /// <summary>Starts consuming the queues, each consumer with this prefetch.</summary>
    Task ConsumeAsync(IReadOnlyCollection<string> queues, ushort prefetch, CancellationToken cancellationToken);

    /// <summary>Stops all consumers. Messages delivered so far stay unacknowledged.</summary>
    Task StopConsumingAsync(CancellationToken cancellationToken);

    /// <summary>Acknowledges a message.</summary>
    Task AckAsync(ulong deliveryTag, CancellationToken cancellationToken);

    /// <summary>Rejects a message, putting it back in its queue or not.</summary>
    Task NackAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken);
}

/// <summary>
/// <see cref="IGatewayBroker"/> on the API's RabbitMQ connection.
/// </summary>
public sealed class RabbitMQGatewayBroker(RabbitMQConnectionFactory connectionFactory, IOptions<RabbitMQOptions> options, ILoggerFactory loggerFactory) : IGatewayBroker, IAsyncDisposable
{
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<RabbitMQGatewayBroker>();
    private readonly SemaphoreSlim _publishLock = new(1, 1);
    private IChannel _publishChannel;

    /// <inheritdoc/>
    public async Task DeclareJobQueuesAsync(IReadOnlyCollection<(string Queue, string RoutingPattern)> queues, CancellationToken cancellationToken)
    {
        await using var channel = await connectionFactory.CreateChannelAsync(cancellationToken);

        await channel.ExchangeDeclareAsync(WorkerConstant.ExchangeName, "topic", durable: true, autoDelete: false, arguments: null, cancellationToken: cancellationToken);
        await channel.ExchangeDeclareAsync(WorkerConstant.DeadLetterExchangeName, "direct", durable: true, autoDelete: false, arguments: null, cancellationToken: cancellationToken);
        await channel.QueueDeclareAsync(WorkerConstant.Queues.FailedOccurrences, durable: true, exclusive: false, autoDelete: false, arguments: options.Value.BuildQueueArguments(), cancellationToken: cancellationToken);
        await channel.QueueBindAsync(WorkerConstant.Queues.FailedOccurrences, WorkerConstant.DeadLetterExchangeName, WorkerConstant.DeadLetterRoutingKey, arguments: null, cancellationToken: cancellationToken);

        var queueArguments = new Dictionary<string, object>
        {
            { "x-dead-letter-exchange", WorkerConstant.DeadLetterExchangeName },
            { "x-dead-letter-routing-key", WorkerConstant.DeadLetterRoutingKey }
        };

        foreach (var (queue, pattern) in queues)
        {
            await channel.QueueDeclareAsync(queue, durable: true, exclusive: false, autoDelete: false, arguments: options.Value.BuildQueueArguments(queueArguments), cancellationToken: cancellationToken);
            await channel.QueueBindAsync(queue, WorkerConstant.ExchangeName, pattern, arguments: null, cancellationToken: cancellationToken);
        }
    }

    /// <inheritdoc/>
    public async Task PublishAsync(string exchange, string routingKey, byte[] body, IDictionary<string, object> headers, string correlationId, CancellationToken cancellationToken)
    {
        await _publishLock.WaitAsync(cancellationToken);

        try
        {
            if (_publishChannel is not { IsOpen: true })
            {
                if (_publishChannel != null)
                    await QuietlyDisposeAsync(_publishChannel);

                _publishChannel = await connectionFactory.CreateChannelAsync(enablePublisherConfirms: true, cancellationToken);
            }

            var properties = new BasicProperties { Persistent = true, CorrelationId = correlationId, Headers = headers };

            await _publishChannel.BasicPublishAsync(exchange, routingKey, mandatory: false, basicProperties: properties, body: body, cancellationToken: cancellationToken);
        }
        finally
        {
            _publishLock.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<IGatewayBrokerChannel> OpenChannelAsync(Func<GatewayDelivery, Task> onDelivery, CancellationToken cancellationToken)
        => new Channel(await connectionFactory.CreateChannelAsync(cancellationToken), onDelivery, _logger);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (_publishChannel != null)
            await QuietlyDisposeAsync(_publishChannel);
    }

    private static async Task QuietlyDisposeAsync(IChannel channel)
    {
        try
        {
            await channel.DisposeAsync();
        }
        catch (Exception)
        {
            // Already closed.
        }
    }

    private sealed class Channel(IChannel channel, Func<GatewayDelivery, Task> onDelivery, IMilvaLogger logger) : IGatewayBrokerChannel
    {
        // IChannel is not thread-safe.
        private readonly SemaphoreSlim _lock = new(1, 1);
        private readonly List<string> _consumerTags = [];

        public bool IsOpen => channel.IsOpen;

        public async Task ConsumeAsync(IReadOnlyCollection<string> queues, ushort prefetch, CancellationToken cancellationToken)
        {
            await _lock.WaitAsync(cancellationToken);

            try
            {
                // Per consumer (global: false), so it also works with quorum queues.
                await channel.BasicQosAsync(0, Math.Max((ushort)1, prefetch), global: false, cancellationToken);

                foreach (var queue in queues)
                {
                    var consumer = new AsyncEventingBasicConsumer(channel);
                    var consumedQueue = queue;

                    consumer.ReceivedAsync += (_, ea) => onDelivery(new GatewayDelivery(ea.DeliveryTag,
                                                                                         consumedQueue,
                                                                                         ea.Redelivered,
                                                                                         ea.Body.ToArray(),
                                                                                         ea.BasicProperties.CorrelationId,
                                                                                         Decode(ea.BasicProperties.Headers)));

                    _consumerTags.Add(await channel.BasicConsumeAsync(queue, autoAck: false, consumer: consumer, cancellationToken: cancellationToken));
                }
            }
            finally
            {
                _lock.Release();
            }
        }

        public async Task StopConsumingAsync(CancellationToken cancellationToken)
        {
            await _lock.WaitAsync(cancellationToken);

            try
            {
                foreach (var tag in _consumerTags)
                {
                    if (channel.IsOpen)
                        await channel.BasicCancelAsync(tag, noWait: false, cancellationToken);
                }
            }
            finally
            {
                _consumerTags.Clear();
                _lock.Release();
            }
        }

        public async Task AckAsync(ulong deliveryTag, CancellationToken cancellationToken)
        {
            await _lock.WaitAsync(cancellationToken);

            try
            {
                await channel.BasicAckAsync(deliveryTag, multiple: false, CancellationToken.None);
            }
            finally
            {
                _lock.Release();
            }
        }

        public async Task NackAsync(ulong deliveryTag, bool requeue, CancellationToken cancellationToken)
        {
            await _lock.WaitAsync(cancellationToken);

            try
            {
                await channel.BasicNackAsync(deliveryTag, multiple: false, requeue: requeue, CancellationToken.None);
            }
            finally
            {
                _lock.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                // Closing returns the unacknowledged messages to their queues.
                if (channel.IsOpen)
                    await channel.CloseAsync();
            }
            catch (Exception ex)
            {
                logger.Debug("Closing a worker gateway channel failed: {Message}", ex.Message);
            }

            await QuietlyDisposeAsync(channel);
            _lock.Dispose();
        }

        private static Dictionary<string, object> Decode(IDictionary<string, object> headers)
        {
            var decoded = new Dictionary<string, object>(StringComparer.Ordinal);

            if (headers == null)
                return decoded;

            foreach (var (name, value) in headers)
                decoded[name] = value is byte[] bytes ? Encoding.UTF8.GetString(bytes) : value;

            return decoded;
        }
    }
}
