using Fulow.Domain;
using Fulow.Domain.Enums;
using Fulow.Application.Interfaces;
using Amazon;
using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using Azure.Messaging.ServiceBus;
using Confluent.Kafka;
using Microsoft.Extensions.Options;
using Fulow.Application.Features.Workflows.WorkflowTriggers.Events;
using RabbitMQ.Client;
using RabbitMQ.Client.Exceptions;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fulow.Infrastructure.Services.Triggers.Sources;

/// <summary>
/// A message a queue trigger received.
/// </summary>
/// <param name="Id">Id of the message; null when the broker gives none.</param>
/// <param name="Body">Body.</param>
/// <param name="Headers">Headers or attributes.</param>
/// <param name="Native">What the broker needs to acknowledge it.</param>
public sealed record QueueMessage(string Id, byte[] Body, Dictionary<string, string> Headers, object Native)
{
    /// <summary>
    /// The event of a source that builds its own (a database change); null for a message, whose event is built from its
    /// body and headers.
    /// </summary>
    public JsonObject Event { get; init; }

    /// <summary>
    /// What makes the message the same message when it is delivered again; null when it has no id.
    /// </summary>
    public string Key => Id == null ? null : EventTriggerExpressions.Key("msg", Id);
}

/// <summary>
/// Receives messages of a queue or topic, one batch at a time. Messages are acknowledged after their run is created,
/// and given back when it could not be.
/// </summary>
public interface IQueueTriggerConsumer : IAsyncDisposable
{
    /// <summary>
    /// Up to <paramref name="max"/> messages; waits at most <paramref name="wait"/> for the first one.
    /// </summary>
    Task<IReadOnlyList<QueueMessage>> ReceiveAsync(int max, TimeSpan wait, CancellationToken cancellationToken);

    /// <summary>
    /// The message is done with.
    /// </summary>
    Task AckAsync(QueueMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// The message is given back, to be delivered again.
    /// </summary>
    Task NackAsync(QueueMessage message, CancellationToken cancellationToken);

    /// <summary>
    /// Checks that the queue can be read, without receiving: for a test. Returns what it found, and messages it could
    /// look at without taking them (only brokers that can).
    /// </summary>
    Task<(string Description, IReadOnlyList<QueueMessage> Sample)> DescribeAsync(int max, CancellationToken cancellationToken);

    /// <summary>
    /// Where the consumer is in its stream, for a source that keeps a position of its own (the LSN of a database); null
    /// for the others. Kept as the trigger's watermark after every acknowledgement.
    /// </summary>
    string Position => null;

    /// <summary>
    /// What keeps a source that reconnects by itself (a WebSocket) from receiving right now; null when nothing does.
    /// Kept as the trigger's last error while it lasts.
    /// </summary>
    string Problem => null;
}

/// <summary>
/// Makes the consumer of a queue trigger.
/// </summary>
public sealed class QueueConsumerFactory(EventTriggerSecrets secrets, IOptions<EventTriggerOptions> options)
{
    /// <summary>
    /// Connects.
    /// </summary>
    /// <exception cref="EventTriggerException">It cannot.</exception>
    public async Task<IQueueTriggerConsumer> CreateAsync(WorkflowTrigger trigger, IStreamTriggerConfig settings, CancellationToken cancellationToken)
    {
        var allowPrivate = options.Value.AllowPrivateAddresses;

        switch (settings)
        {
            case DatabaseTriggerConfig database:
                return await PostgresChangeConsumer.CreateAsync(trigger, database, await secrets.GetAsync(trigger, database.ConnectionSecret, cancellationToken), allowPrivate, cancellationToken);

            case WebSocketTriggerConfig webSocket:
                var headers = new Dictionary<string, string>(webSocket.Headers ?? [], StringComparer.OrdinalIgnoreCase);

                foreach (var (name, secretName) in webSocket.SecretHeaders ?? [])
                    headers[name] = await secrets.GetAsync(trigger, secretName, cancellationToken);

                return await WebSocketConsumer.CreateAsync(webSocket, headers, allowPrivate, cancellationToken);

            case not QueueTriggerConfig:
                throw new EventTriggerException("The trigger is not one that reads a stream.");
        }

        var config = (QueueTriggerConfig)settings;
        var secret = await secrets.GetAsync(trigger, config.ConnectionSecret, cancellationToken);

        // Consumer groups keep the names they had before Milvaion was renamed Fulow, so a trigger goes on where it stopped.
        switch (config.Broker)
        {
            case "rabbitmq":
                return await RabbitMqConsumer.CreateAsync(secret, config, allowPrivate, cancellationToken);

            case "kafka":
                await TriggerNetwork.CheckAsync(config.BootstrapServers.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(TriggerNetwork.HostOf), allowPrivate, cancellationToken);
                return new KafkaConsumer(config, secret, $"milvaion-trigger-{trigger.Id:N}");

            case "sqs":
                await TriggerNetwork.ResolveAsync(new Uri(config.ServiceUrl ?? config.Queue).Host, allowPrivate, cancellationToken);
                return new SqsConsumer(config, secret, allowPrivate);

            case "serviceBus":
                return await ServiceBusConsumer.CreateAsync(secret, config, allowPrivate, cancellationToken);

            case "mqtt":
                return await MqttConsumer.CreateAsync(config, secret, config.GroupId ?? $"milvaion-trigger-{trigger.Id:N}", allowPrivate, cancellationToken);

            case "nats":
                return await NatsConsumer.CreateAsync(config, secret, $"milvaion-trigger-{trigger.Id:N}", allowPrivate, cancellationToken);

            case "redisStreams":
                return await RedisStreamConsumer.CreateAsync(config, secret, $"milvaion-trigger-{trigger.Id:N}", allowPrivate, cancellationToken);

            case "pubsub":
                return await PubSubConsumer.CreateAsync(config, secret, allowPrivate, cancellationToken);

            default:
                throw new EventTriggerException($"The broker '{config.Broker}' is not supported.");
        }
    }

    /// <summary>
    /// The event of one message.
    /// </summary>
    public static JsonObject ToEvent(QueueMessage message, IStreamTriggerConfig config, DateTime receivedAt)
    {
        if (message.Event != null)
        {
            var built = message.Event.DeepClone().AsObject();
            built["receivedAt"] = receivedAt;
            return built;
        }

        var headers = new JsonObject();

        foreach (var (name, value) in message.Headers)
            headers[name] = value;

        return new JsonObject
        {
            ["messageId"] = message.Id,
            ["body"] = Body(message.Body, config.BodyFormat),
            ["headers"] = headers,
            ["broker"] = config.SourceName,
            ["queue"] = config.StreamName,
            ["receivedAt"] = receivedAt,
        };
    }

    /// <summary>
    /// The event of a batch.
    /// </summary>
    public static JsonObject ToBatchEvent(IReadOnlyList<QueueMessage> messages, IStreamTriggerConfig config, DateTime receivedAt)
        => new()
        {
            ["messages"] = new JsonArray([.. messages.Select(m => (JsonNode)ToEvent(m, config, receivedAt))]),
            ["count"] = messages.Count,
            ["broker"] = config.SourceName,
            ["queue"] = config.StreamName,
            ["receivedAt"] = receivedAt,
        };

    /// <summary>
    /// A body as the event holds it: parsed when it is JSON and the format is json, text otherwise.
    /// </summary>
    public static JsonNode Body(byte[] body, string format)
    {
        if (body == null || body.Length == 0)
            return null;

        var text = Encoding.UTF8.GetString(body);

        if (format == "json")
        {
            try
            {
                return JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                // Text after all.
            }
        }

        return JsonValue.Create(text);
    }
}

/// <summary>
/// RabbitMQ: messages are taken one by one with basic.get and acknowledged by delivery tag.
/// </summary>
internal sealed class RabbitMqConsumer(IConnection connection, IChannel channel, string queue) : IQueueTriggerConsumer
{
    public static async Task<RabbitMqConsumer> CreateAsync(string uri, QueueTriggerConfig config, bool allowPrivate, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var address) || address.Scheme is not ("amqp" or "amqps"))
            throw new EventTriggerException("The connection secret of a RabbitMQ trigger must be an amqp:// or amqps:// URI.");

        await TriggerNetwork.ResolveAsync(address.Host, allowPrivate, cancellationToken);

        IConnection connection = null;

        try
        {
            var factory = new ConnectionFactory { Uri = address, ClientProvidedName = "fulow-trigger", AutomaticRecoveryEnabled = false };

            connection = await factory.CreateConnectionAsync(cancellationToken);

            var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

            // Passive: the queue must be there; a trigger does not make one.
            await channel.QueueDeclarePassiveAsync(config.Queue, cancellationToken);

            return new RabbitMqConsumer(connection, channel, config.Queue);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (connection != null)
                await connection.DisposeAsync();

            throw new EventTriggerException(ex is OperationInterruptedException { ShutdownReason.ReplyCode: 404 }
                ? $"The queue '{config.Queue}' does not exist."
                : $"RabbitMQ cannot be reached: {ex.Message}");
        }
    }

    public async Task<IReadOnlyList<QueueMessage>> ReceiveAsync(int max, TimeSpan wait, CancellationToken cancellationToken)
    {
        var messages = new List<QueueMessage>();
        var until = DateTime.UtcNow + wait;

        while (messages.Count < max)
        {
            var result = await channel.BasicGetAsync(queue, autoAck: false, cancellationToken);

            if (result == null)
            {
                if (messages.Count > 0 || DateTime.UtcNow >= until)
                    break;

                await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
                continue;
            }

            var headers = new Dictionary<string, string>();

            foreach (var (name, value) in result.BasicProperties?.Headers ?? new Dictionary<string, object>())
                headers[name] = value is byte[] bytes ? Encoding.UTF8.GetString(bytes) : value?.ToString();

            if (result.BasicProperties?.ContentType is { } contentType)
                headers["content-type"] = contentType;

            messages.Add(new QueueMessage(result.BasicProperties?.MessageId, result.Body.ToArray(), headers, result.DeliveryTag));
        }

        return messages;
    }

    public async Task AckAsync(QueueMessage message, CancellationToken cancellationToken) => await channel.BasicAckAsync((ulong)message.Native, false, cancellationToken);

    public async Task NackAsync(QueueMessage message, CancellationToken cancellationToken) => await channel.BasicNackAsync((ulong)message.Native, false, requeue: true, cancellationToken);

    public async Task<(string, IReadOnlyList<QueueMessage>)> DescribeAsync(int max, CancellationToken cancellationToken)
    {
        var declared = await channel.QueueDeclarePassiveAsync(queue, cancellationToken);

        return ($"The queue '{queue}' has {declared.MessageCount} message(s) waiting and {declared.ConsumerCount} consumer(s).", []);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await channel.CloseAsync();
            await connection.CloseAsync();
        }
        catch (Exception)
        {
            // Closing only. Unacknowledged messages go back to the queue.
        }

        await channel.DisposeAsync();
        await connection.DisposeAsync();
    }
}

/// <summary>
/// Kafka: a consumer of the trigger's group that commits the offset of a message once its run is created, and seeks
/// back to a message that is given back. A new group starts at the newest messages.
/// </summary>
internal sealed class KafkaConsumer : IQueueTriggerConsumer
{
    private readonly IConsumer<string, byte[]> _consumer;
    private readonly QueueTriggerConfig _config;
    private readonly ConsumerConfig _consumerConfig;
    private readonly Dictionary<TopicPartition, Offset> _rewound = [];
    private bool _subscribed;

    public KafkaConsumer(QueueTriggerConfig config, string secret, string defaultGroup)
    {
        _config = config;
        _consumerConfig = new ConsumerConfig
        {
            BootstrapServers = config.BootstrapServers,
            GroupId = config.GroupId ?? defaultGroup,
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false,
            AutoOffsetReset = AutoOffsetReset.Latest,
            ClientId = "fulow-trigger",
            SocketTimeoutMs = 30_000,
        };

        if (config.Username != null)
        {
            _consumerConfig.SecurityProtocol = SecurityProtocol.SaslSsl;
            _consumerConfig.SaslUsername = config.Username;
            _consumerConfig.SaslPassword = secret;
            _consumerConfig.SaslMechanism = config.SaslMechanism switch
            {
                "scramSha256" => SaslMechanism.ScramSha256,
                "scramSha512" => SaslMechanism.ScramSha512,
                _ => SaslMechanism.Plain,
            };
        }

        _consumer = new ConsumerBuilder<string, byte[]>(_consumerConfig).SetLogHandler((_, _) => { }).SetErrorHandler((_, _) => { }).Build();
    }

    public Task<IReadOnlyList<QueueMessage>> ReceiveAsync(int max, TimeSpan wait, CancellationToken cancellationToken) => Task.Run<IReadOnlyList<QueueMessage>>(() =>
    {
        if (!_subscribed)
        {
            _consumer.Subscribe(_config.Queue);
            _subscribed = true;
        }

        var messages = new List<QueueMessage>();
        var until = DateTime.UtcNow + wait;

        _rewound.Clear();

        try
        {
            while (messages.Count < max && !cancellationToken.IsCancellationRequested)
            {
                var left = until - DateTime.UtcNow;
                var result = _consumer.Consume(messages.Count == 0 ? (left > TimeSpan.Zero ? left : TimeSpan.Zero) : TimeSpan.Zero);

                if (result == null || result.IsPartitionEOF)
                    break;

                var headers = new Dictionary<string, string>();

                foreach (var header in result.Message.Headers ?? [])
                    headers[header.Key] = Encoding.UTF8.GetString(header.GetValueBytes());

                if (result.Message.Key != null)
                    headers["key"] = result.Message.Key;

                messages.Add(new QueueMessage($"{result.Topic}:{result.Partition.Value}:{result.Offset.Value}", result.Message.Value, headers, result.TopicPartitionOffset));
            }
        }
        catch (ConsumeException ex)
        {
            throw new EventTriggerException($"Kafka could not be read: {ex.Error.Reason}");
        }

        return messages;
    }, cancellationToken);

    public Task AckAsync(QueueMessage message, CancellationToken cancellationToken)
    {
        var position = (TopicPartitionOffset)message.Native;

        _consumer.Commit([new TopicPartitionOffset(position.TopicPartition, position.Offset + 1)]);

        return Task.CompletedTask;
    }

    public Task NackAsync(QueueMessage message, CancellationToken cancellationToken)
    {
        var position = (TopicPartitionOffset)message.Native;

        // Back to the first message given back of each partition; later ones come again after it.
        if (_rewound.TryGetValue(position.TopicPartition, out var rewound) && rewound.Value <= position.Offset.Value)
            return Task.CompletedTask;

        _rewound[position.TopicPartition] = position.Offset;
        _consumer.Seek(position);

        return Task.CompletedTask;
    }

    public Task<(string, IReadOnlyList<QueueMessage>)> DescribeAsync(int max, CancellationToken cancellationToken) => Task.Run<(string, IReadOnlyList<QueueMessage>)>(() =>
    {
        using var admin = new AdminClientBuilder(new AdminClientConfig(_consumerConfig)).Build();

        try
        {
            var metadata = admin.GetMetadata(_config.Queue, TimeSpan.FromSeconds(15));
            var topic = metadata.Topics.FirstOrDefault(t => t.Topic == _config.Queue);

            if (topic == null || topic.Error.IsError)
                throw new EventTriggerException($"The topic '{_config.Queue}' cannot be read: {topic?.Error.Reason ?? "it does not exist"}.");

            return ($"The topic '{_config.Queue}' has {topic.Partitions.Count} partition(s) on {metadata.Brokers.Count} broker(s).", []);
        }
        catch (KafkaException ex)
        {
            throw new EventTriggerException($"Kafka cannot be reached: {ex.Error.Reason}");
        }
    }, cancellationToken);

    public ValueTask DisposeAsync()
    {
        try
        {
            if (_subscribed)
                _consumer.Close();
        }
        catch (Exception)
        {
            // Closing only.
        }

        _consumer.Dispose();

        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Amazon SQS: a message is deleted once its run is created, and made visible again when it is given back.
/// </summary>
internal sealed class SqsConsumer(QueueTriggerConfig config, string secretKey, bool allowPrivate) : IQueueTriggerConsumer
{
    private readonly AmazonSQSClient _client = new(new BasicAWSCredentials(config.Username, secretKey), Config(config, allowPrivate));

    private static AmazonSQSConfig Config(QueueTriggerConfig config, bool allowPrivate)
    {
        var sqsConfig = new AmazonSQSConfig { HttpClientFactory = new GuardedAwsHttpClientFactory(allowPrivate), Timeout = TimeSpan.FromSeconds(60) };

        if (config.ServiceUrl != null)
        {
            sqsConfig.ServiceURL = config.ServiceUrl;
            sqsConfig.AuthenticationRegion = config.Region;
        }
        else
        {
            sqsConfig.RegionEndpoint = RegionEndpoint.GetBySystemName(config.Region);
        }

        return sqsConfig;
    }

    public async Task<IReadOnlyList<QueueMessage>> ReceiveAsync(int max, TimeSpan wait, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _client.ReceiveMessageAsync(new ReceiveMessageRequest
            {
                QueueUrl = config.Queue,
                MaxNumberOfMessages = Math.Clamp(max, 1, 10),
                WaitTimeSeconds = (int)Math.Clamp(wait.TotalSeconds, 0, 20),
                MessageAttributeNames = ["All"],
            }, cancellationToken);

            return [.. (response.Messages ?? []).Select(m => new QueueMessage(m.MessageId,
                                                                              Encoding.UTF8.GetBytes(m.Body ?? string.Empty),
                                                                              (m.MessageAttributes ?? []).ToDictionary(a => a.Key, a => a.Value.StringValue),
                                                                              m.ReceiptHandle))];
        }
        catch (AmazonServiceException ex)
        {
            throw new EventTriggerException($"SQS could not be read: {ex.Message}");
        }
    }

    public Task AckAsync(QueueMessage message, CancellationToken cancellationToken) => _client.DeleteMessageAsync(config.Queue, (string)message.Native, cancellationToken);

    public Task NackAsync(QueueMessage message, CancellationToken cancellationToken) => _client.ChangeMessageVisibilityAsync(config.Queue, (string)message.Native, 0, cancellationToken);

    public async Task<(string, IReadOnlyList<QueueMessage>)> DescribeAsync(int max, CancellationToken cancellationToken)
    {
        try
        {
            var attributes = await _client.GetQueueAttributesAsync(new GetQueueAttributesRequest { QueueUrl = config.Queue, AttributeNames = ["ApproximateNumberOfMessages"] }, cancellationToken);

            return ($"The queue has about {attributes.ApproximateNumberOfMessages} message(s) waiting.", []);
        }
        catch (AmazonServiceException ex)
        {
            throw new EventTriggerException($"SQS cannot be read: {ex.Message}");
        }
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Azure Service Bus: messages are locked when received, completed once their run is created and abandoned when given back.
/// </summary>
internal sealed class ServiceBusConsumer(ServiceBusClient client, ServiceBusReceiver receiver, QueueTriggerConfig config) : IQueueTriggerConsumer
{
    public static async Task<ServiceBusConsumer> CreateAsync(string connectionString, QueueTriggerConfig config, bool allowPrivate, CancellationToken cancellationToken)
    {
        ServiceBusConnectionStringProperties properties;

        try
        {
            properties = ServiceBusConnectionStringProperties.Parse(connectionString);
        }
        catch (FormatException)
        {
            throw new EventTriggerException("The connection secret of a Service Bus trigger must be a Service Bus connection string.");
        }

        await TriggerNetwork.ResolveAsync(properties.Endpoint.Host, allowPrivate, cancellationToken);

        var client = new ServiceBusClient(connectionString);
        var options = new ServiceBusReceiverOptions { ReceiveMode = ServiceBusReceiveMode.PeekLock };
        var receiver = config.Subscription == null ? client.CreateReceiver(config.Queue, options) : client.CreateReceiver(config.Queue, config.Subscription, options);

        return new ServiceBusConsumer(client, receiver, config);
    }

    public async Task<IReadOnlyList<QueueMessage>> ReceiveAsync(int max, TimeSpan wait, CancellationToken cancellationToken)
    {
        try
        {
            var messages = await receiver.ReceiveMessagesAsync(max, wait, cancellationToken);

            return [.. messages.Select(m => new QueueMessage(m.MessageId, m.Body.ToArray(), m.ApplicationProperties.ToDictionary(p => p.Key, p => p.Value?.ToString()), m))];
        }
        catch (ServiceBusException ex)
        {
            throw new EventTriggerException($"Service Bus could not be read: {ex.Reason}: {ex.Message}");
        }
        catch (UnauthorizedAccessException)
        {
            throw new EventTriggerException("Service Bus refused the connection string.");
        }
    }

    public Task AckAsync(QueueMessage message, CancellationToken cancellationToken) => receiver.CompleteMessageAsync((ServiceBusReceivedMessage)message.Native, cancellationToken);

    public Task NackAsync(QueueMessage message, CancellationToken cancellationToken) => receiver.AbandonMessageAsync((ServiceBusReceivedMessage)message.Native, cancellationToken: cancellationToken);

    public async Task<(string, IReadOnlyList<QueueMessage>)> DescribeAsync(int max, CancellationToken cancellationToken)
    {
        try
        {
            var peeked = await receiver.PeekMessagesAsync(max, cancellationToken: cancellationToken);

            var sample = peeked.Select(m => new QueueMessage(m.MessageId, m.Body.ToArray(), m.ApplicationProperties.ToDictionary(p => p.Key, p => p.Value?.ToString()), null)).ToList();

            return ($"'{config.Queue}'{(config.Subscription == null ? string.Empty : $"/{config.Subscription}")} can be read; {sample.Count} message(s) looked at.", sample);
        }
        catch (ServiceBusException ex)
        {
            throw new EventTriggerException($"Service Bus cannot be read: {ex.Reason}: {ex.Message}");
        }
        catch (UnauthorizedAccessException)
        {
            throw new EventTriggerException("Service Bus refused the connection string.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await receiver.DisposeAsync();
        await client.DisposeAsync();
    }
}
