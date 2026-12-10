using Azure.Core;
using Azure.Identity;
using Azure.Messaging.EventHubs;
using Azure.Messaging.EventHubs.Producer;
using Azure.Messaging.ServiceBus;
using MessagingWorker.Options;
using MessagingWorker.Services;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace MessagingWorker.Jobs;

/// <summary>
/// Sends messages to an Azure Service Bus queue or topic (Kestra azure.servicebus Publish), in size-limited batches.
/// </summary>
public class ServiceBusPublishJob(IOptions<MessagingWorkerOptions> options) : IAsyncJobWithResult<ServiceBusPublishJobData, PublishResult>
{
    private readonly MessagingWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<PublishResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<ServiceBusPublishJobData>() ?? throw new PermanentJobException("ServiceBusPublishJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.EntityPath))
            throw new PermanentJobException("EntityPath is required.");

        var messages = MessageMapper.Collect(data, _options);
        var connection = ConnectionResolver.Resolve("Service Bus", _options.ServiceBus, data.ConnectionName, data.Connection, _options.AllowInlineConnections);
        var busMessages = messages.Select((m, i) => AzureMessagingMapping.ToServiceBusMessage(m, i, data)).ToList();

        context.LogInformation($"Sending {messages.Count} message(s) to Service Bus entity '{data.EntityPath}'");

        await using var client = AzureMessagingClients.CreateServiceBus(connection);
        await using var sender = client.CreateSender(data.EntityPath);

        var result = new PublishResult { Transport = "ServiceBus", Destination = data.EntityPath };

        try
        {
            if (data.ScheduledEnqueueTimeUtc is { } at)
            {
                var sequences = await sender.ScheduleMessagesAsync(busMessages, at, context.CancellationToken);

                for (var i = 0; i < sequences.Count; i++)
                    result.Messages.Add(new PublishedMessage { Index = i, Id = busMessages[i].MessageId, Offset = sequences[i] });

                result.Published = sequences.Count;
            }
            else
            {
                var index = 0;

                while (index < busMessages.Count)
                {
                    using var batch = await sender.CreateMessageBatchAsync(context.CancellationToken);
                    var start = index;

                    while (index < busMessages.Count && batch.TryAddMessage(busMessages[index]))
                        index++;

                    if (index == start)
                        throw new PermanentJobException($"Message {index} is larger than a Service Bus batch allows ({batch.MaxSizeInBytes} bytes).");

                    await sender.SendMessagesAsync(batch, context.CancellationToken);

                    for (var i = start; i < index; i++)
                        result.Messages.Add(new PublishedMessage { Index = i, Id = busMessages[i].MessageId });

                    result.Published = index;
                }
            }
        }
        catch (ServiceBusException ex) when (!ex.IsTransient)
        {
            throw new PermanentJobException($"Service Bus refused the messages ({ex.Reason}): {ex.Message} ({result.Published} of {messages.Count} sent).", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new PermanentJobException($"Service Bus denied access: {ex.Message}", ex);
        }

        context.LogInformation($"Service Bus accepted {result.Published} message(s)");

        return result;
    }
}

/// <summary>
/// Receives up to MaxMessages messages from an Azure Service Bus queue or subscription and returns them.
/// </summary>
public class ServiceBusConsumeBatchJob(IOptions<MessagingWorkerOptions> options) : IAsyncJobWithResult<ServiceBusConsumeBatchJobData, ConsumeResult>
{
    private readonly MessagingWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<ConsumeResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<ServiceBusConsumeBatchJobData>() ?? throw new PermanentJobException("ServiceBusConsumeBatchJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.EntityPath))
            throw new PermanentJobException("EntityPath is required.");

        var budget = ConsumeBudget.For(data, _options);
        var connection = ConnectionResolver.Resolve("Service Bus", _options.ServiceBus, data.ConnectionName, data.Connection, _options.AllowInlineConnections);
        var source = string.IsNullOrWhiteSpace(data.SubscriptionName) ? data.EntityPath : $"{data.EntityPath}/subscriptions/{data.SubscriptionName}";

        context.LogInformation($"Receiving up to {budget.MaxMessages} message(s) from Service Bus '{source}' ({data.Mode}) for at most {budget.MaxWait.TotalSeconds:0} s");

        await using var client = AzureMessagingClients.CreateServiceBus(connection);
        var receiverOptions = new ServiceBusReceiverOptions { ReceiveMode = ServiceBusReceiveMode.PeekLock, PrefetchCount = 0 };
        await using var receiver = string.IsNullOrWhiteSpace(data.SubscriptionName)
            ? client.CreateReceiver(data.EntityPath, receiverOptions)
            : client.CreateReceiver(data.EntityPath, data.SubscriptionName, receiverOptions);

        var result = new ConsumeResult { Transport = "ServiceBus", Source = source };
        long? nextSequence = null;

        // Abandoned only at the end, so this job does not receive them a second time.
        var toAbandon = new List<ServiceBusReceivedMessage>();

        try
        {
            while ((result.StopReason = budget.StopReason()) == null)
            {
                IReadOnlyList<ServiceBusReceivedMessage> received;

                if (data.Mode == ServiceBusSettleMode.Peek)
                {
                    received = await receiver.PeekMessagesAsync(budget.Remaining, nextSequence, context.CancellationToken);

                    if (received.Count == 0)
                    {
                        // Peek does not wait; pause briefly instead of spinning.
                        var pause = budget.NextWait(TimeSpan.FromMilliseconds(500));

                        if (pause > TimeSpan.Zero)
                            await Task.Delay(pause, context.CancellationToken);

                        continue;
                    }

                    nextSequence = received[^1].SequenceNumber + 1;
                }
                else
                {
                    var wait = budget.NextWait(TimeSpan.FromSeconds(30));

                    if (wait <= TimeSpan.Zero)
                        continue;

                    received = await receiver.ReceiveMessagesAsync(budget.Remaining, wait, context.CancellationToken);
                }

                var stop = false;

                foreach (var message in received)
                {
                    if (stop || !budget.TryAccept(message.Body.ToMemory().Length))
                    {
                        stop = true;

                        if (data.Mode != ServiceBusSettleMode.Peek)
                            await receiver.AbandonMessageAsync(message, cancellationToken: context.CancellationToken);

                        continue;
                    }

                    result.Messages.Add(AzureMessagingMapping.ToReceived(message, data.BodyFormat));

                    if (data.Mode == ServiceBusSettleMode.Complete)
                        await receiver.CompleteMessageAsync(message, context.CancellationToken);
                    else if (data.Mode == ServiceBusSettleMode.Abandon)
                        toAbandon.Add(message);
                }

                if (stop)
                    break;
            }
        }
        catch (ServiceBusException ex) when (ex.Reason == ServiceBusFailureReason.MessagingEntityNotFound)
        {
            throw new PermanentJobException($"Service Bus entity '{source}' does not exist.", ex);
        }

        foreach (var message in toAbandon)
            await receiver.AbandonMessageAsync(message, cancellationToken: context.CancellationToken);

        result.StopReason ??= budget.StopReason();
        result.Count = result.Messages.Count;
        result.Truncated = budget.Truncated;

        context.LogInformation($"Received {result.Count} message(s); stopped: {result.StopReason}");

        return result;
    }
}

/// <summary>
/// Sends events to an Azure Event Hub (Kestra azure.eventhubs Produce), grouped into batches by partition key.
/// </summary>
public class EventHubsPublishJob(IOptions<MessagingWorkerOptions> options) : IAsyncJobWithResult<EventHubsPublishJobData, PublishResult>
{
    private readonly MessagingWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<PublishResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<EventHubsPublishJobData>() ?? throw new PermanentJobException("EventHubsPublishJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.EventHubName))
            throw new PermanentJobException("EventHubName is required.");

        var messages = MessageMapper.Collect(data, _options);
        var connection = ConnectionResolver.Resolve("Event Hubs", _options.EventHubs, data.ConnectionName, data.Connection, _options.AllowInlineConnections);

        if (!string.IsNullOrWhiteSpace(data.PartitionId) && messages.Any(m => !string.IsNullOrEmpty(m.Key)))
            throw new PermanentJobException("Give either PartitionId or message Keys (partition keys), not both.");

        context.LogInformation($"Sending {messages.Count} event(s) to Event Hub '{data.EventHubName}'");

        await using var producer = AzureMessagingClients.CreateEventHubProducer(connection, data.EventHubName);

        var result = new PublishResult { Transport = "EventHubs", Destination = data.EventHubName };

        try
        {
            // Events of one batch share a partition key, so consecutive messages with the same key go together.
            var index = 0;

            while (index < messages.Count)
            {
                var key = string.IsNullOrEmpty(messages[index].Key) ? null : messages[index].Key;
                var batchOptions = new CreateBatchOptions();

                if (!string.IsNullOrWhiteSpace(data.PartitionId))
                    batchOptions.PartitionId = data.PartitionId;
                else if (key != null)
                    batchOptions.PartitionKey = key;

                using var batch = await producer.CreateBatchAsync(batchOptions, context.CancellationToken);
                var start = index;

                while (index < messages.Count
                       && string.Equals(string.IsNullOrEmpty(messages[index].Key) ? null : messages[index].Key, key, StringComparison.Ordinal)
                       && batch.TryAdd(AzureMessagingMapping.ToEventData(messages[index], index)))
                    index++;

                if (index == start)
                    throw new PermanentJobException($"Event {index} is larger than an Event Hubs batch allows ({batch.MaximumSizeInBytes} bytes).");

                await producer.SendAsync(batch, context.CancellationToken);

                for (var i = start; i < index; i++)
                    result.Messages.Add(new PublishedMessage { Index = i, Id = messages[i].MessageId, Partition = data.PartitionId });

                result.Published = index;
            }
        }
        catch (EventHubsException ex) when (!ex.IsTransient)
        {
            throw new PermanentJobException($"Event Hubs refused the events ({ex.Reason}): {ex.Message} ({result.Published} of {messages.Count} sent).", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new PermanentJobException($"Event Hubs denied access: {ex.Message}", ex);
        }

        context.LogInformation($"Event Hubs accepted {result.Published} event(s)");

        return result;
    }
}

/// <summary>
/// Azure messaging clients of a connection.
/// </summary>
public static class AzureMessagingClients
{
    /// <summary>
    /// Credential of a connection without a connection string: a service principal when it has a secret, otherwise the
    /// default Azure credential chain (managed identity, workload identity, environment).
    /// </summary>
    public static TokenCredential CreateCredential(string tenantId, string clientId, string clientSecret)
    {
        if (!string.IsNullOrWhiteSpace(clientSecret))
        {
            if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(clientId))
                throw new PermanentJobException("A client secret needs TenantId and ClientId.");

            return new ClientSecretCredential(tenantId, clientId, clientSecret);
        }

        var options = new DefaultAzureCredentialOptions();

        if (!string.IsNullOrWhiteSpace(clientId))
            options.ManagedIdentityClientId = clientId;

        if (!string.IsNullOrWhiteSpace(tenantId))
            options.TenantId = tenantId;

        return new DefaultAzureCredential(options);
    }

    /// <summary>A Service Bus client.</summary>
    public static ServiceBusClient CreateServiceBus(AzureMessagingConnection connection)
    {
        if (!string.IsNullOrWhiteSpace(connection.ConnectionString))
            return new ServiceBusClient(connection.ConnectionString);

        if (string.IsNullOrWhiteSpace(connection.FullyQualifiedNamespace))
            throw new PermanentJobException("Service Bus connection has neither ConnectionString nor FullyQualifiedNamespace.");

        return new ServiceBusClient(connection.FullyQualifiedNamespace, CreateCredential(connection.TenantId, connection.ClientId, connection.ClientSecret));
    }

    /// <summary>An Event Hubs producer.</summary>
    public static EventHubProducerClient CreateEventHubProducer(AzureMessagingConnection connection, string eventHubName)
    {
        if (!string.IsNullOrWhiteSpace(connection.ConnectionString))
            return new EventHubProducerClient(connection.ConnectionString, eventHubName);

        if (string.IsNullOrWhiteSpace(connection.FullyQualifiedNamespace))
            throw new PermanentJobException("Event Hubs connection has neither ConnectionString nor FullyQualifiedNamespace.");

        return new EventHubProducerClient(connection.FullyQualifiedNamespace, eventHubName, CreateCredential(connection.TenantId, connection.ClientId, connection.ClientSecret));
    }
}

/// <summary>
/// Mapping between messages and Azure messaging types.
/// </summary>
public static class AzureMessagingMapping
{
    /// <summary>
    /// The Service Bus message: native content type, ids and subject; headers as application properties.
    /// </summary>
    public static ServiceBusMessage ToServiceBusMessage(OutgoingMessage message, int index, ServiceBusPublishJobData data)
    {
        var busMessage = new ServiceBusMessage(BinaryData.FromBytes(MessageMapper.GetBody(message, index)))
        {
            ContentType = MessageMapper.ResolveContentType(message),
            CorrelationId = message.CorrelationId,
            Subject = data.Subject
        };

        if (!string.IsNullOrWhiteSpace(message.MessageId))
            busMessage.MessageId = message.MessageId;

        if (!string.IsNullOrEmpty(message.Key))
        {
            if (data.KeyAs == ServiceBusKeyUse.SessionId)
                busMessage.SessionId = message.Key;
            else if (data.KeyAs == ServiceBusKeyUse.PartitionKey)
                busMessage.PartitionKey = message.Key;
        }

        if (data.TimeToLiveSeconds is > 0)
            busMessage.TimeToLive = TimeSpan.FromSeconds(data.TimeToLiveSeconds.Value);

        foreach (var (name, value) in MessageMapper.BuildHeaders(message, contentTypeAsHeader: false, idsAsHeaders: false))
            busMessage.ApplicationProperties[name] = value;

        return busMessage;
    }

    /// <summary>
    /// The Event Hubs event: native content type and ids; headers as properties.
    /// </summary>
    public static EventData ToEventData(OutgoingMessage message, int index)
    {
        var eventData = new EventData(BinaryData.FromBytes(MessageMapper.GetBody(message, index)))
        {
            ContentType = MessageMapper.ResolveContentType(message),
            CorrelationId = message.CorrelationId
        };

        if (!string.IsNullOrWhiteSpace(message.MessageId))
            eventData.MessageId = message.MessageId;

        foreach (var (name, value) in MessageMapper.BuildHeaders(message, contentTypeAsHeader: false, idsAsHeaders: false))
            eventData.Properties[name] = value;

        return eventData;
    }

    /// <summary>
    /// A received Service Bus message as a result entry.
    /// </summary>
    public static ReceivedMessage ToReceived(ServiceBusReceivedMessage message, ConsumedBodyFormat format)
    {
        var (body, encoding) = MessageMapper.DecodeReceivedBody(message.Body.ToMemory().Span, format);

        return new ReceivedMessage
        {
            Body = body,
            BodyEncoding = encoding,
            Key = message.SessionId ?? message.PartitionKey,
            MessageId = message.MessageId,
            CorrelationId = message.CorrelationId,
            ContentType = message.ContentType,
            Headers = message.ApplicationProperties.ToDictionary(p => p.Key, p => Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture)),
            Timestamp = message.EnqueuedTime,
            Metadata = new()
            {
                ["sequenceNumber"] = message.SequenceNumber,
                ["deliveryCount"] = message.DeliveryCount,
                ["subject"] = message.Subject
            }
        };
    }
}
