using Amazon;
using Amazon.Runtime;
using Amazon.SQS;
using Amazon.SQS.Model;
using MessagingWorker.Options;
using MessagingWorker.Services;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Text;

namespace MessagingWorker.Jobs;

/// <summary>
/// Sends messages to an Amazon SQS queue (Kestra aws.sqs.Publish) in batches of up to ten, failing on any entry SQS did not accept.
/// </summary>
public class SqsPublishJob(IOptions<MessagingWorkerOptions> options) : IAsyncJobWithResult<SqsPublishJobData, PublishResult>
{
    private const int _maxBatchBytes = 256 * 1024;

    private readonly MessagingWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<PublishResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<SqsPublishJobData>() ?? throw new PermanentJobException("SqsPublishJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.Queue))
            throw new PermanentJobException("Queue is required.");

        var messages = MessageMapper.Collect(data, _options);
        var connection = ConnectionResolver.Resolve("SQS", _options.Sqs, data.ConnectionName, data.Connection, _options.AllowInlineConnections);

        using var sqs = SqsClients.Create(connection);

        var queueUrl = await SqsClients.ResolveQueueUrlAsync(sqs, data.Queue, context.CancellationToken);
        var fifo = queueUrl.EndsWith(".fifo", StringComparison.OrdinalIgnoreCase);
        var entries = new List<(int Index, SendMessageBatchRequestEntry Entry)>();

        for (var i = 0; i < messages.Count; i++)
            entries.Add((i, SqsMapping.ToEntry(messages[i], i, fifo, data.DelaySeconds)));

        context.LogInformation($"Sending {messages.Count} message(s) to SQS queue {queueUrl}");

        var result = new PublishResult { Transport = "SQS", Destination = queueUrl };

        foreach (var batch in MessageMapper.Batch(entries, 10, _maxBatchBytes, e => Encoding.UTF8.GetByteCount(e.Entry.MessageBody)))
        {
            var response = await sqs.SendMessageBatchAsync(new SendMessageBatchRequest { QueueUrl = queueUrl, Entries = [.. batch.Select(b => b.Entry)] }, context.CancellationToken);

            foreach (var success in (response.Successful ?? []).OrderBy(s => int.Parse(s.Id)))
            {
                result.Messages.Add(new PublishedMessage { Index = int.Parse(success.Id), Id = success.MessageId, Offset = long.TryParse(success.SequenceNumber, out var sequence) ? sequence : null });
                result.Published++;
            }

            if (response.Failed is { Count: > 0 } failed)
            {
                var first = failed[0];
                var failure = $"SQS refused {failed.Count} message(s), first message {first.Id}: {first.Code} {first.Message} ({result.Published} of {messages.Count} published).";

                if (failed.All(f => f.SenderFault == true))
                    throw new PermanentJobException(failure);

                throw new InvalidOperationException(failure);
            }
        }

        context.LogInformation($"SQS accepted {result.Published} message(s)");

        return result;
    }
}

/// <summary>
/// Receives up to MaxMessages messages from an SQS queue and returns them, for polling-style flows.
/// </summary>
public class SqsConsumeBatchJob(IOptions<MessagingWorkerOptions> options) : IAsyncJobWithResult<SqsConsumeBatchJobData, ConsumeResult>
{
    private readonly MessagingWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<ConsumeResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<SqsConsumeBatchJobData>() ?? throw new PermanentJobException("SqsConsumeBatchJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.Queue))
            throw new PermanentJobException("Queue is required.");

        var budget = ConsumeBudget.For(data, _options);
        var connection = ConnectionResolver.Resolve("SQS", _options.Sqs, data.ConnectionName, data.Connection, _options.AllowInlineConnections);

        using var sqs = SqsClients.Create(connection);

        var queueUrl = await SqsClients.ResolveQueueUrlAsync(sqs, data.Queue, context.CancellationToken);
        var result = new ConsumeResult { Transport = "SQS", Source = queueUrl };
        var accepted = new List<Message>();

        context.LogInformation($"Receiving up to {budget.MaxMessages} message(s) from SQS queue {queueUrl} for at most {budget.MaxWait.TotalSeconds:0} s");

        while ((result.StopReason = budget.StopReason()) == null)
        {
            var wait = budget.NextWait(TimeSpan.FromSeconds(20));
            var response = await sqs.ReceiveMessageAsync(new ReceiveMessageRequest
            {
                QueueUrl = queueUrl,
                MaxNumberOfMessages = Math.Clamp(budget.Remaining, 1, 10),
                WaitTimeSeconds = (int)Math.Floor(wait.TotalSeconds),
                VisibilityTimeout = data.VisibilityTimeoutSeconds,
                MessageAttributeNames = ["All"],
                MessageSystemAttributeNames = ["All"]
            }, context.CancellationToken);

            var received = response.Messages ?? [];
            var rejected = new List<Message>();

            foreach (var message in received)
            {
                if (budget.TryAccept(Encoding.UTF8.GetByteCount(message.Body ?? "")))
                {
                    accepted.Add(message);
                    result.Messages.Add(SqsMapping.ToReceived(message, data.BodyFormat));
                }
                else
                {
                    rejected.Add(message);
                }
            }

            // Messages over the result size go straight back on the queue.
            foreach (var message in rejected)
                await sqs.ChangeMessageVisibilityAsync(new ChangeMessageVisibilityRequest { QueueUrl = queueUrl, ReceiptHandle = message.ReceiptHandle, VisibilityTimeout = 0 }, context.CancellationToken);

            if (rejected.Count > 0)
                break;

            if (received.Count == 0 && wait < TimeSpan.FromSeconds(1))
                await Task.Delay(wait, context.CancellationToken);
        }

        result.StopReason ??= budget.StopReason();

        if (data.DeleteAfterRead && accepted.Count > 0)
        {
            foreach (var chunk in accepted.Chunk(10))
            {
                var response = await sqs.DeleteMessageBatchAsync(new DeleteMessageBatchRequest
                {
                    QueueUrl = queueUrl,
                    Entries = [.. chunk.Select((m, i) => new DeleteMessageBatchRequestEntry { Id = i.ToString(), ReceiptHandle = m.ReceiptHandle })]
                }, context.CancellationToken);

                if (response.Failed is { Count: > 0 } failed)
                    context.LogWarning($"SQS could not delete {failed.Count} message(s); they will be delivered again: {failed[0].Code} {failed[0].Message}");
            }
        }

        result.Count = result.Messages.Count;
        result.Truncated = budget.Truncated;

        context.LogInformation($"Received {result.Count} message(s){(data.DeleteAfterRead ? " and deleted them" : "")}; stopped: {result.StopReason}");

        return result;
    }
}

/// <summary>
/// SQS clients and queue URLs.
/// </summary>
public static class SqsClients
{
    /// <summary>
    /// A client for the connection: its keys, or the default AWS credential chain when it has none.
    /// </summary>
    public static AmazonSQSClient Create(AwsConnection connection)
    {
        var config = new AmazonSQSConfig();

        if (!string.IsNullOrWhiteSpace(connection.ServiceUrl))
        {
            config.ServiceURL = connection.ServiceUrl;

            if (!string.IsNullOrWhiteSpace(connection.Region))
                config.AuthenticationRegion = connection.Region;
        }
        else if (!string.IsNullOrWhiteSpace(connection.Region))
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(connection.Region);
        }

        if (string.IsNullOrWhiteSpace(connection.AccessKeyId))
            return new AmazonSQSClient(config);

        AWSCredentials credentials = string.IsNullOrWhiteSpace(connection.SessionToken)
            ? new BasicAWSCredentials(connection.AccessKeyId, connection.SecretAccessKey)
            : new SessionAWSCredentials(connection.AccessKeyId, connection.SecretAccessKey, connection.SessionToken);

        return new AmazonSQSClient(credentials, config);
    }

    /// <summary>
    /// The queue's URL: the value itself when it is one, otherwise looked up by name.
    /// </summary>
    public static async Task<string> ResolveQueueUrlAsync(IAmazonSQS sqs, string queue, CancellationToken cancellationToken)
    {
        queue = queue.Trim();

        if (queue.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || queue.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            return queue;

        try
        {
            return (await sqs.GetQueueUrlAsync(queue, cancellationToken)).QueueUrl;
        }
        catch (QueueDoesNotExistException ex)
        {
            throw new PermanentJobException($"SQS queue '{queue}' does not exist.", ex);
        }
    }
}

/// <summary>
/// Mapping between messages and SQS entries.
/// </summary>
public static class SqsMapping
{
    /// <summary>
    /// The batch entry of a message. Headers, content type and correlation id become string message attributes. On FIFO
    /// queues the Key is the message group id and the MessageId the de-duplication id.
    /// </summary>
    public static SendMessageBatchRequestEntry ToEntry(OutgoingMessage message, int index, bool fifo, int? delaySeconds)
    {
        var attributes = MessageMapper.BuildHeaders(message, contentTypeAsHeader: true, idsAsHeaders: !fifo);

        if (fifo)
        {
            if (!string.IsNullOrWhiteSpace(message.CorrelationId) && !attributes.Any(a => a.Key.Equals(MessageMapper.CorrelationIdHeader, StringComparison.OrdinalIgnoreCase)))
                attributes.Add(new(MessageMapper.CorrelationIdHeader, message.CorrelationId));

            if (string.IsNullOrWhiteSpace(message.Key))
                throw new PermanentJobException($"Message {index}: FIFO queues need a Key, which is used as the message group id.");

            if (delaySeconds is > 0)
                throw new PermanentJobException("DelaySeconds cannot be used with FIFO queues.");
        }

        if (MessageMapper.ValidateSqsAttributes(attributes) is { } problem)
            throw new PermanentJobException($"Message {index}: {problem}");

        var entry = new SendMessageBatchRequestEntry
        {
            Id = index.ToString(),
            MessageBody = MessageMapper.GetBodyText(message),
            DelaySeconds = fifo ? null : delaySeconds
        };

        if (attributes.Count > 0)
            entry.MessageAttributes = attributes.ToDictionary(a => a.Key, a => new MessageAttributeValue { DataType = "String", StringValue = a.Value });

        if (fifo)
        {
            entry.MessageGroupId = message.Key;

            if (!string.IsNullOrWhiteSpace(message.MessageId))
                entry.MessageDeduplicationId = message.MessageId;
        }

        if (string.IsNullOrEmpty(entry.MessageBody))
            throw new PermanentJobException($"Message {index}: SQS does not accept empty bodies.");

        return entry;
    }

    /// <summary>
    /// A received SQS message as a result entry.
    /// </summary>
    public static ReceivedMessage ToReceived(Message message, ConsumedBodyFormat format)
    {
        var (body, encoding) = MessageMapper.DecodeReceivedText(message.Body, format);
        var headers = message.MessageAttributes?.ToDictionary(a => a.Key, a => a.Value.StringValue ?? (a.Value.BinaryValue != null ? Convert.ToBase64String(a.Value.BinaryValue.ToArray()) : null));
        var system = message.Attributes ?? [];

        return new ReceivedMessage
        {
            Body = body,
            BodyEncoding = encoding,
            MessageId = message.MessageId,
            Key = system.GetValueOrDefault("MessageGroupId"),
            ContentType = headers?.GetValueOrDefault(MessageMapper.ContentTypeHeader),
            CorrelationId = headers?.GetValueOrDefault(MessageMapper.CorrelationIdHeader),
            Headers = headers,
            Timestamp = long.TryParse(system.GetValueOrDefault("SentTimestamp"), out var sent) ? DateTimeOffset.FromUnixTimeMilliseconds(sent) : null,
            Metadata = system.ToDictionary(a => a.Key, a => (object)a.Value)
        };
    }
}
