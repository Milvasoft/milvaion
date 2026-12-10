using MessagingWorker.Options;
using MessagingWorker.Services;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;

namespace MessagingWorker.Jobs;

/// <summary>
/// Publishes messages to a RabbitMQ exchange (Kestra amqp.Publish) with publisher confirms. Uses its own connection,
/// never the RabbitMQ connection Milvaion's worker SDK keeps.
/// </summary>
public class RabbitMqPublishJob(IOptions<MessagingWorkerOptions> options) : IAsyncJobWithResult<RabbitMqPublishJobData, PublishResult>
{
    private readonly MessagingWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<PublishResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<RabbitMqPublishJobData>() ?? throw new PermanentJobException("RabbitMqPublishJobData is required but was null.");
        var exchange = data.Exchange ?? "";
        var routingKey = data.RoutingKey ?? "";

        if (exchange.Length == 0 && routingKey.Length == 0)
            throw new PermanentJobException("Give an Exchange, or a RoutingKey naming the queue for the default exchange.");

        var messages = MessageMapper.Collect(data, _options);
        var connection = ConnectionResolver.Resolve("RabbitMQ", _options.RabbitMQ, data.ConnectionName, data.Connection, _options.AllowInlineConnections);
        var destination = exchange.Length == 0 ? $"queue '{routingKey}'" : $"exchange '{exchange}' with routing key '{routingKey}'";

        context.LogInformation($"Publishing {messages.Count} message(s) to RabbitMQ {destination}");

        await using var amqp = await RabbitMqSettings.CreateFactory(connection).CreateConnectionAsync(context.CancellationToken);
        await using var channel = await amqp.CreateChannelAsync(new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), context.CancellationToken);

        var result = new PublishResult { Transport = "RabbitMQ", Destination = exchange.Length == 0 ? routingKey : exchange };

        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            var properties = new BasicProperties
            {
                ContentType = MessageMapper.ResolveContentType(message),
                MessageId = message.MessageId,
                CorrelationId = message.CorrelationId,
                Persistent = data.Persistent,
                Timestamp = new AmqpTimestamp(DateTimeOffset.UtcNow.ToUnixTimeSeconds())
            };

            var headers = MessageMapper.BuildHeaders(message, contentTypeAsHeader: false, idsAsHeaders: false);

            if (headers.Count > 0)
                properties.Headers = headers.ToDictionary(h => h.Key, h => (object)h.Value);

            if (data.ExpirationMs is { } ttl)
                properties.Expiration = ttl.ToString();

            if (data.Priority is { } priority)
                properties.Priority = (byte)priority;

            try
            {
                // With confirmation tracking the call returns once the broker confirmed the message.
                await channel.BasicPublishAsync(exchange, routingKey, data.Mandatory, properties, MessageMapper.GetBody(message, i), context.CancellationToken);
            }
            catch (PublishException ex)
            {
                var reason = ex.IsReturn ? "it could not be routed to any queue" : "the broker refused it";

                throw new PermanentJobException($"RabbitMQ message {i} was not published: {reason} ({result.Published} of {messages.Count} published).", ex);
            }

            result.Messages.Add(new PublishedMessage { Index = i, Id = message.MessageId });
            result.Published++;
        }

        context.LogInformation($"RabbitMQ confirmed {result.Published} message(s)");

        return result;
    }
}

/// <summary>
/// Reads up to MaxMessages messages from a RabbitMQ queue and returns them, for polling-style flows.
/// </summary>
public class RabbitMqConsumeBatchJob(IOptions<MessagingWorkerOptions> options) : IAsyncJobWithResult<RabbitMqConsumeBatchJobData, ConsumeResult>
{
    private static readonly TimeSpan _emptyQueuePause = TimeSpan.FromMilliseconds(250);

    private readonly MessagingWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<ConsumeResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<RabbitMqConsumeBatchJobData>() ?? throw new PermanentJobException("RabbitMqConsumeBatchJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.Queue))
            throw new PermanentJobException("Queue is required.");

        var budget = ConsumeBudget.For(data, _options);
        var connection = ConnectionResolver.Resolve("RabbitMQ", _options.RabbitMQ, data.ConnectionName, data.Connection, _options.AllowInlineConnections);

        context.LogInformation($"Reading up to {budget.MaxMessages} message(s) from RabbitMQ queue '{data.Queue}' for at most {budget.MaxWait.TotalSeconds:0} s");

        await using var amqp = await RabbitMqSettings.CreateFactory(connection).CreateConnectionAsync(context.CancellationToken);
        await using var channel = await amqp.CreateChannelAsync(cancellationToken: context.CancellationToken);

        var result = new ConsumeResult { Transport = "RabbitMQ", Source = data.Queue };
        ulong lastAccepted = 0;

        try
        {
            while ((result.StopReason = budget.StopReason()) == null)
            {
                var delivery = await channel.BasicGetAsync(data.Queue, autoAck: false, context.CancellationToken);

                if (delivery == null)
                {
                    var pause = budget.NextWait(_emptyQueuePause);

                    if (pause > TimeSpan.Zero)
                        await Task.Delay(pause, context.CancellationToken);

                    continue;
                }

                if (!budget.TryAccept(delivery.Body.Length))
                {
                    // Over the result size: give this one back untouched.
                    await channel.BasicNackAsync(delivery.DeliveryTag, multiple: false, requeue: true, context.CancellationToken);
                    break;
                }

                result.Messages.Add(ToReceived(delivery, data.BodyFormat));
                lastAccepted = delivery.DeliveryTag;
            }

            result.StopReason ??= budget.StopReason();

            if (lastAccepted > 0)
            {
                if (data.Acknowledge)
                    await channel.BasicAckAsync(lastAccepted, multiple: true, context.CancellationToken);
                else
                    await channel.BasicNackAsync(lastAccepted, multiple: true, requeue: true, context.CancellationToken);
            }
        }
        catch (OperationInterruptedException ex) when (ex.ShutdownReason?.ReplyCode == 404)
        {
            throw new PermanentJobException($"RabbitMQ queue '{data.Queue}' does not exist.", ex);
        }

        result.Count = result.Messages.Count;
        result.Truncated = budget.Truncated;

        context.LogInformation($"Read {result.Count} message(s) ({(data.Acknowledge ? "acknowledged" : "requeued")}); stopped: {result.StopReason}");

        return result;
    }

    private static ReceivedMessage ToReceived(BasicGetResult delivery, ConsumedBodyFormat format)
    {
        var (body, encoding) = MessageMapper.DecodeReceivedBody(delivery.Body.Span, format);
        var properties = delivery.BasicProperties;

        return new ReceivedMessage
        {
            Body = body,
            BodyEncoding = encoding,
            MessageId = properties?.MessageId,
            CorrelationId = properties?.CorrelationId,
            ContentType = properties?.ContentType,
            Headers = properties?.Headers?.ToDictionary(h => h.Key, h => HeaderValue(h.Value)),
            Timestamp = properties != null && properties.IsTimestampPresent() ? DateTimeOffset.FromUnixTimeSeconds(properties.Timestamp.UnixTime) : null,
            Metadata = new()
            {
                ["exchange"] = delivery.Exchange,
                ["routingKey"] = delivery.RoutingKey,
                ["redelivered"] = delivery.Redelivered,
                ["messagesLeft"] = delivery.MessageCount
            }
        };
    }

    private static string HeaderValue(object value) => value switch
    {
        null => null,
        byte[] bytes => MessageMapper.HeaderText(bytes),
        _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)
    };
}

/// <summary>
/// RabbitMQ client settings of a connection.
/// </summary>
public static class RabbitMqSettings
{
    /// <summary>
    /// A connection factory for the connection.
    /// </summary>
    public static ConnectionFactory CreateFactory(RabbitMqConnection connection)
    {
        var factory = new ConnectionFactory { ClientProvidedName = "milvaion-messaging-worker" };

        if (!string.IsNullOrWhiteSpace(connection.Uri))
        {
            if (!System.Uri.TryCreate(connection.Uri, UriKind.Absolute, out var uri) || (uri.Scheme != "amqp" && uri.Scheme != "amqps"))
                throw new PermanentJobException("RabbitMQ Uri must be an absolute amqp:// or amqps:// URI.");

            factory.Uri = uri;
        }
        else
        {
            if (string.IsNullOrWhiteSpace(connection.Host))
                throw new PermanentJobException("RabbitMQ connection has neither Uri nor Host.");

            var tls = connection.UseTls == true;

            factory.HostName = connection.Host;
            factory.Port = connection.Port ?? (tls ? 5671 : 5672);
            factory.VirtualHost = string.IsNullOrWhiteSpace(connection.VirtualHost) ? "/" : connection.VirtualHost;

            if (tls)
                factory.Ssl = new SslOption { Enabled = true, ServerName = connection.Host };
        }

        if (!string.IsNullOrEmpty(connection.Username))
            factory.UserName = connection.Username;

        if (!string.IsNullOrEmpty(connection.Password))
            factory.Password = connection.Password;

        return factory;
    }
}
