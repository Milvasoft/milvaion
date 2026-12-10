using Google.Apis.Auth.OAuth2;
using Google.Cloud.PubSub.V1;
using Google.Protobuf;
using Grpc.Core;
using MessagingWorker.Options;
using MessagingWorker.Services;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace MessagingWorker.Jobs;

/// <summary>
/// Publishes messages to a Google Cloud Pub/Sub topic (Kestra gcp.pubsub.Publish); each message's server id is returned.
/// </summary>
public class PubSubPublishJob(IOptions<MessagingWorkerOptions> options) : IAsyncJobWithResult<PubSubPublishJobData, PublishResult>
{
    private readonly MessagingWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<PublishResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<PubSubPublishJobData>() ?? throw new PermanentJobException("PubSubPublishJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.Topic))
            throw new PermanentJobException("Topic is required.");

        var messages = MessageMapper.Collect(data, _options);
        var connection = ConnectionResolver.Resolve("Pub/Sub", _options.PubSub, data.ConnectionName, data.Connection, _options.AllowInlineConnections);
        var topic = PubSubMapping.ParseTopic(data.Topic, connection.ProjectId);
        var pubsubMessages = messages.Select((m, i) => PubSubMapping.ToPubsubMessage(m, i)).ToList();

        var builder = new PublisherClientBuilder
        {
            TopicName = topic,
            Settings = new PublisherClient.Settings { EnableMessageOrdering = pubsubMessages.Any(m => m.OrderingKey.Length > 0) }
        };

        if (!string.IsNullOrWhiteSpace(connection.EmulatorHost))
        {
            builder.Endpoint = connection.EmulatorHost;
            builder.ChannelCredentials = ChannelCredentials.Insecure;
        }
        else if (!string.IsNullOrWhiteSpace(connection.CredentialsJson))
        {
            builder.GoogleCredential = CredentialFactory.FromJson<ServiceAccountCredential>(connection.CredentialsJson).ToGoogleCredential();
        }

        context.LogInformation($"Publishing {messages.Count} message(s) to Pub/Sub topic {topic}");

        var publisher = await builder.BuildAsync(context.CancellationToken);
        var result = new PublishResult { Transport = "PubSub", Destination = topic.ToString() };

        try
        {
            var ids = await Task.WhenAll(pubsubMessages.Select(publisher.PublishAsync));

            for (var i = 0; i < ids.Length; i++)
                result.Messages.Add(new PublishedMessage { Index = i, Id = ids[i] });

            result.Published = ids.Length;
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.NotFound or StatusCode.PermissionDenied or StatusCode.InvalidArgument or StatusCode.Unauthenticated)
        {
            throw new PermanentJobException($"Pub/Sub refused the messages: {ex.Status.Detail}", ex);
        }
        finally
        {
            await publisher.ShutdownAsync(TimeSpan.FromSeconds(15));
        }

        context.LogInformation($"Pub/Sub accepted {result.Published} message(s)");

        return result;
    }
}

/// <summary>
/// Mapping between messages and Pub/Sub messages.
/// </summary>
public static class PubSubMapping
{
    /// <summary>
    /// Topic name from a topic id (with the connection's project) or a full projects/{p}/topics/{t} name.
    /// </summary>
    public static TopicName ParseTopic(string topic, string projectId)
    {
        topic = topic.Trim();

        if (topic.StartsWith("projects/", StringComparison.Ordinal))
            return TopicName.Parse(topic);

        if (string.IsNullOrWhiteSpace(projectId))
            throw new PermanentJobException("Pub/Sub topic is a bare id but the connection has no ProjectId.");

        return TopicName.FromProjectTopic(projectId, topic);
    }

    /// <summary>
    /// The Pub/Sub message: headers, content type and ids as attributes, Key as ordering key.
    /// </summary>
    public static PubsubMessage ToPubsubMessage(OutgoingMessage message, int index)
    {
        var attributes = MessageMapper.BuildHeaders(message, contentTypeAsHeader: true, idsAsHeaders: true);

        if (MessageMapper.ValidatePubSubAttributes(attributes) is { } problem)
            throw new PermanentJobException($"Message {index}: {problem}");

        var pubsubMessage = new PubsubMessage
        {
            Data = ByteString.CopyFrom(MessageMapper.GetBody(message, index)),
            OrderingKey = message.Key ?? ""
        };

        foreach (var (name, value) in attributes)
            pubsubMessage.Attributes[name] = value;

        if (pubsubMessage.Data.IsEmpty && pubsubMessage.Attributes.Count == 0)
            throw new PermanentJobException($"Message {index}: Pub/Sub needs a body or at least one attribute.");

        return pubsubMessage;
    }
}
