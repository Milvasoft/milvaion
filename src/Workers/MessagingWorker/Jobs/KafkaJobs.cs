using Confluent.Kafka;
using MessagingWorker.Options;
using MessagingWorker.Services;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace MessagingWorker.Jobs;

/// <summary>
/// Publishes messages to a Kafka topic (Kestra kafka.Produce). Each message is awaited until the brokers acknowledge it.
/// </summary>
public class KafkaPublishJob(IOptions<MessagingWorkerOptions> options) : IAsyncJobWithResult<KafkaPublishJobData, PublishResult>
{
    private readonly MessagingWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<PublishResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<KafkaPublishJobData>() ?? throw new PermanentJobException("KafkaPublishJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.Topic))
            throw new PermanentJobException("Topic is required.");

        var messages = MessageMapper.Collect(data, _options);
        var connection = ConnectionResolver.Resolve("Kafka", _options.Kafka, data.ConnectionName, data.Connection, _options.AllowInlineConnections);

        var config = new ProducerConfig(KafkaSettings.Build(connection))
        {
            Acks = data.Acks switch
            {
                KafkaAcks.Leader => Confluent.Kafka.Acks.Leader,
                KafkaAcks.None => Confluent.Kafka.Acks.None,
                _ => Confluent.Kafka.Acks.All
            },
            MessageTimeoutMs = data.DeliveryTimeoutSeconds * 1000,
            EnableIdempotence = data.Acks == KafkaAcks.All ? true : null
        };

        context.LogInformation($"Publishing {messages.Count} message(s) to Kafka topic '{data.Topic}'");

        using var producer = new ProducerBuilder<byte[], byte[]>(config).Build();

        var result = new PublishResult { Transport = "Kafka", Destination = data.Topic };

        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            var kafkaMessage = new Message<byte[], byte[]>
            {
                Key = string.IsNullOrEmpty(message.Key) ? null : System.Text.Encoding.UTF8.GetBytes(message.Key),
                Value = MessageMapper.GetBody(message, i),
                Headers = new Headers()
            };

            foreach (var (name, value) in MessageMapper.ToByteHeaders(MessageMapper.BuildHeaders(message, contentTypeAsHeader: true, idsAsHeaders: true)))
                kafkaMessage.Headers.Add(name, value);

            DeliveryResult<byte[], byte[]> delivery;

            try
            {
                delivery = data.Partition is { } partition
                    ? await producer.ProduceAsync(new TopicPartition(data.Topic, new Partition(partition)), kafkaMessage, context.CancellationToken)
                    : await producer.ProduceAsync(data.Topic, kafkaMessage, context.CancellationToken);
            }
            catch (ProduceException<byte[], byte[]> ex)
            {
                var failure = $"Kafka did not accept message {i} ({result.Published} of {messages.Count} published): {ex.Error.Reason}";

                if (ex.Error.IsFatal || ex.Error.Code is ErrorCode.TopicAuthorizationFailed or ErrorCode.ClusterAuthorizationFailed or ErrorCode.MsgSizeTooLarge or ErrorCode.UnknownTopicOrPart)
                    throw new PermanentJobException(failure, ex);

                throw new InvalidOperationException(failure, ex);
            }

            result.Messages.Add(new PublishedMessage { Index = i, Partition = delivery.Partition.Value.ToString(), Offset = delivery.Offset.Value });
            result.Published++;
        }

        context.LogInformation($"Kafka acknowledged {result.Published} message(s) on '{data.Topic}'");

        return result;
    }
}

/// <summary>
/// Reads up to MaxMessages records from Kafka and returns them, for polling-style flows.
/// </summary>
public class KafkaConsumeBatchJob(IOptions<MessagingWorkerOptions> options) : IAsyncJobWithResult<KafkaConsumeBatchJobData, ConsumeResult>
{
    private readonly MessagingWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public Task<ConsumeResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<KafkaConsumeBatchJobData>() ?? throw new PermanentJobException("KafkaConsumeBatchJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.Topic))
            throw new PermanentJobException("Topic is required.");

        if (string.IsNullOrWhiteSpace(data.GroupId))
            throw new PermanentJobException("GroupId is required.");

        var budget = ConsumeBudget.For(data, _options);
        var connection = ConnectionResolver.Resolve("Kafka", _options.Kafka, data.ConnectionName, data.Connection, _options.AllowInlineConnections);
        var topics = data.Topic.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var config = new ConsumerConfig(KafkaSettings.Build(connection))
        {
            GroupId = data.GroupId,
            EnableAutoCommit = false,
            EnableAutoOffsetStore = false,
            AutoOffsetReset = data.AutoOffsetReset == KafkaOffsetReset.Latest ? AutoOffsetReset.Latest : AutoOffsetReset.Earliest
        };

        context.LogInformation($"Reading up to {budget.MaxMessages} record(s) from Kafka topic(s) {string.Join(", ", topics)} as group '{data.GroupId}' for at most {budget.MaxWait.TotalSeconds:0} s");

        // The Kafka consumer blocks, so it runs on a pool thread.
        return Task.Run(() =>
        {
            // Joining the group can take seconds; the idle time only starts once partitions are assigned.
            budget.IdlePaused = true;

            using var consumer = new ConsumerBuilder<byte[], byte[]>(config)
                .SetPartitionsAssignedHandler((_, partitions) => budget.IdlePaused = false)
                .Build();

            consumer.Subscribe(topics);

            var result = new ConsumeResult { Transport = "Kafka", Source = string.Join(",", topics) };
            var nextOffsets = new Dictionary<TopicPartition, Offset>();

            try
            {
                while ((result.StopReason = budget.StopReason()) == null)
                {
                    context.CancellationToken.ThrowIfCancellationRequested();

                    var record = consumer.Consume(budget.NextWait(TimeSpan.FromSeconds(1)));

                    if (record == null || record.IsPartitionEOF)
                        continue;

                    if (!budget.TryAccept(record.Message.Value?.Length ?? 0))
                        break;

                    var (body, encoding) = MessageMapper.DecodeReceivedBody(record.Message.Value ?? [], data.BodyFormat);
                    var headers = record.Message.Headers?.GroupBy(h => h.Key).ToDictionary(g => g.Key, g => MessageMapper.HeaderText(g.Last().GetValueBytes()));

                    result.Messages.Add(new ReceivedMessage
                    {
                        Body = body,
                        BodyEncoding = encoding,
                        Key = record.Message.Key == null ? null : MessageMapper.HeaderText(record.Message.Key),
                        ContentType = headers?.GetValueOrDefault(MessageMapper.ContentTypeHeader),
                        MessageId = headers?.GetValueOrDefault(MessageMapper.MessageIdHeader),
                        CorrelationId = headers?.GetValueOrDefault(MessageMapper.CorrelationIdHeader),
                        Headers = headers,
                        Timestamp = record.Message.Timestamp.Type == TimestampType.NotAvailable ? null : record.Message.Timestamp.UtcDateTime,
                        Metadata = new() { ["topic"] = record.Topic, ["partition"] = record.Partition.Value, ["offset"] = record.Offset.Value }
                    });

                    nextOffsets[record.TopicPartition] = record.Offset + 1;
                }

                result.StopReason ??= budget.StopReason();

                if (data.CommitOffsets && nextOffsets.Count > 0)
                {
                    consumer.Commit(nextOffsets.Select(o => new TopicPartitionOffset(o.Key, o.Value)));
                    context.LogInformation($"Committed offsets of {nextOffsets.Count} partition(s)");
                }
            }
            catch (ConsumeException ex)
            {
                throw new InvalidOperationException($"Kafka consume failed: {ex.Error.Reason}", ex);
            }
            finally
            {
                consumer.Close();
            }

            result.Count = result.Messages.Count;
            result.Truncated = budget.Truncated;

            context.LogInformation($"Read {result.Count} record(s); stopped: {result.StopReason}");

            return result;
        }, context.CancellationToken);
    }
}

/// <summary>
/// librdkafka settings of a connection.
/// </summary>
public static class KafkaSettings
{
    /// <summary>
    /// Client configuration entries. Extra Properties are applied last.
    /// </summary>
    public static Dictionary<string, string> Build(KafkaConnection connection)
    {
        if (string.IsNullOrWhiteSpace(connection.BootstrapServers))
            throw new PermanentJobException("Kafka connection has no BootstrapServers.");

        var config = new ClientConfig
        {
            BootstrapServers = connection.BootstrapServers,
            ClientId = string.IsNullOrWhiteSpace(connection.ClientId) ? "milvaion-messaging-worker" : connection.ClientId
        };

        if (!string.IsNullOrWhiteSpace(connection.SecurityProtocol))
            config.SecurityProtocol = ParseEnum<SecurityProtocol>(connection.SecurityProtocol, "SecurityProtocol");

        if (!string.IsNullOrWhiteSpace(connection.SaslMechanism))
            config.SaslMechanism = ParseEnum<SaslMechanism>(connection.SaslMechanism, "SaslMechanism");

        if (!string.IsNullOrWhiteSpace(connection.Username))
            config.SaslUsername = connection.Username;

        if (!string.IsNullOrWhiteSpace(connection.Password))
            config.SaslPassword = connection.Password;

        var entries = config.ToDictionary(e => e.Key, e => e.Value);

        if (connection.Properties != null)
        {
            foreach (var (key, value) in connection.Properties)
                entries[key] = value;
        }

        return entries;
    }

    private static T ParseEnum<T>(string value, string name) where T : struct, Enum
        => Enum.TryParse<T>(value.Replace("_", ""), ignoreCase: true, out var parsed)
            ? parsed
            : throw new PermanentJobException($"Kafka {name} '{value}' is not one of: {string.Join(", ", Enum.GetNames<T>())}.");
}
