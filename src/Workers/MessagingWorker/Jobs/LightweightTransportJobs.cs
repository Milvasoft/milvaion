using MessagingWorker.Options;
using MessagingWorker.Services;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using MQTTnet;
using MQTTnet.Formatter;
using MQTTnet.Protocol;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Net;
using StackExchange.Redis;

namespace MessagingWorker.Jobs;

/// <summary>
/// Publishes messages to a NATS subject (Kestra nats.Produce). With JetStream each message waits for the stream's
/// acknowledgement; core NATS confirms with a round trip to the server once all messages are written.
/// </summary>
public class NatsPublishJob(IOptions<MessagingWorkerOptions> options) : IAsyncJobWithResult<NatsPublishJobData, PublishResult>
{
    private readonly MessagingWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<PublishResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<NatsPublishJobData>() ?? throw new PermanentJobException("NatsPublishJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.Subject))
            throw new PermanentJobException("Subject is required.");

        var messages = MessageMapper.Collect(data, _options);
        var connection = ConnectionResolver.Resolve("NATS", _options.Nats, data.ConnectionName, data.Connection, _options.AllowInlineConnections);

        if (string.IsNullOrWhiteSpace(connection.Url))
            throw new PermanentJobException("NATS connection has no Url.");

        var auth = NatsAuthOpts.Default;

        if (!string.IsNullOrEmpty(connection.Username))
            auth = auth with { Username = connection.Username, Password = connection.Password };

        if (!string.IsNullOrEmpty(connection.Token))
            auth = auth with { Token = connection.Token };

        context.LogInformation($"Publishing {messages.Count} message(s) to NATS subject '{data.Subject}'{(data.JetStream ? " through JetStream" : "")}");

        await using var nats = new NatsConnection(NatsOpts.Default with { Url = connection.Url, Name = "milvaion-messaging-worker", AuthOpts = auth });
        await nats.ConnectAsync();

        var jetStream = data.JetStream ? nats.CreateJetStreamContext() : null;
        var result = new PublishResult { Transport = "NATS", Destination = data.Subject };

        for (var i = 0; i < messages.Count; i++)
        {
            var message = messages[i];
            var headers = new NatsHeaders();

            // NATS headers have no content type or id fields of their own; JetStream de-duplicates on Nats-Msg-Id.
            foreach (var (name, value) in MessageMapper.BuildHeaders(message, contentTypeAsHeader: true, idsAsHeaders: !data.JetStream))
                headers[name] = value;

            if (data.JetStream && !string.IsNullOrWhiteSpace(message.CorrelationId) && !headers.ContainsKey(MessageMapper.CorrelationIdHeader))
                headers[MessageMapper.CorrelationIdHeader] = message.CorrelationId;

            var body = MessageMapper.GetBody(message, i);

            if (jetStream != null)
            {
                var ack = await jetStream.PublishAsync(data.Subject, body, headers: headers.Count > 0 ? headers : null,
                                                       opts: string.IsNullOrWhiteSpace(message.MessageId) ? null : new NatsJSPubOpts { MsgId = message.MessageId },
                                                       cancellationToken: context.CancellationToken);

                try
                {
                    ack.EnsureSuccess();
                }
                catch (NatsJSApiException ex)
                {
                    throw new PermanentJobException($"JetStream refused message {i}: {ex.Error.Description} ({result.Published} of {messages.Count} published).", ex);
                }

                result.Messages.Add(new PublishedMessage { Index = i, Id = message.MessageId, Partition = ack.Stream, Offset = (long)ack.Seq });
            }
            else
            {
                await nats.PublishAsync(data.Subject, body, headers.Count > 0 ? headers : null, cancellationToken: context.CancellationToken);
                result.Messages.Add(new PublishedMessage { Index = i, Id = message.MessageId });
            }

            result.Published++;
        }

        // The server answers a ping only after every message before it, so this confirms they all arrived.
        if (jetStream == null)
            await nats.PingAsync(context.CancellationToken);

        context.LogInformation($"NATS confirmed {result.Published} message(s)");

        return result;
    }
}

/// <summary>
/// Publishes messages to an MQTT topic (Kestra mqtt.Publish). QoS 1 and 2 wait for the broker's acknowledgement.
/// </summary>
public class MqttPublishJob(IOptions<MessagingWorkerOptions> options) : IAsyncJobWithResult<MqttPublishJobData, PublishResult>
{
    private readonly MessagingWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<PublishResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<MqttPublishJobData>() ?? throw new PermanentJobException("MqttPublishJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.Topic))
            throw new PermanentJobException("Topic is required.");

        var messages = MessageMapper.Collect(data, _options);
        var connection = ConnectionResolver.Resolve("MQTT", _options.Mqtt, data.ConnectionName, data.Connection, _options.AllowInlineConnections);
        var version = MqttSettings.ParseVersion(connection.ProtocolVersion);

        if (version != MqttProtocolVersion.V500 && messages.Any(m => m.Headers is { Count: > 0 } || !string.IsNullOrWhiteSpace(m.ContentType)))
            throw new PermanentJobException("Headers and content type need MQTT 5; set the connection's ProtocolVersion to 5.");

        using var client = new MqttClientFactory().CreateMqttClient();

        var tls = connection.UseTls == true;
        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(connection.Host, connection.Port ?? (tls ? 8883 : 1883))
            .WithClientId(string.IsNullOrWhiteSpace(connection.ClientId) ? $"milvaion-{context.OccurrenceId:N}" : connection.ClientId)
            .WithProtocolVersion(version)
            .WithCleanStart(true)
            .WithTimeout(TimeSpan.FromSeconds(30));

        if (!string.IsNullOrEmpty(connection.Username))
            builder = builder.WithCredentials(connection.Username, connection.Password);

        if (tls)
            builder = builder.WithTlsOptions(o => o.UseTls());

        context.LogInformation($"Publishing {messages.Count} message(s) to MQTT topic '{data.Topic}' with {data.Qos}");

        var connect = await client.ConnectAsync(builder.Build(), context.CancellationToken);

        if (connect.ResultCode != MqttClientConnectResultCode.Success)
            throw new PermanentJobException($"MQTT broker refused the connection: {connect.ResultCode} {connect.ReasonString}");

        var result = new PublishResult { Transport = "MQTT", Destination = data.Topic };

        try
        {
            for (var i = 0; i < messages.Count; i++)
            {
                var message = messages[i];
                var mqttMessage = new MqttApplicationMessageBuilder()
                    .WithTopic(data.Topic)
                    .WithPayload(MessageMapper.GetBody(message, i))
                    .WithQualityOfServiceLevel((MqttQualityOfServiceLevel)(int)data.Qos)
                    .WithRetainFlag(data.Retain);

                if (version == MqttProtocolVersion.V500)
                {
                    if (MessageMapper.ResolveContentType(message) is { } contentType)
                        mqttMessage = mqttMessage.WithContentType(contentType);

                    if (!string.IsNullOrEmpty(message.CorrelationId))
                        mqttMessage = mqttMessage.WithCorrelationData(System.Text.Encoding.UTF8.GetBytes(message.CorrelationId));

                    if (data.MessageExpirySeconds is > 0)
                        mqttMessage = mqttMessage.WithMessageExpiryInterval((uint)data.MessageExpirySeconds.Value);

                    foreach (var (name, value) in MessageMapper.BuildHeaders(message, contentTypeAsHeader: false, idsAsHeaders: false))
                        mqttMessage = mqttMessage.WithUserProperty(name, new ReadOnlyMemory<byte>(System.Text.Encoding.UTF8.GetBytes(value ?? "")));

                    if (!string.IsNullOrWhiteSpace(message.MessageId))
                        mqttMessage = mqttMessage.WithUserProperty(MessageMapper.MessageIdHeader, new ReadOnlyMemory<byte>(System.Text.Encoding.UTF8.GetBytes(message.MessageId)));
                }

                var publish = await client.PublishAsync(mqttMessage.Build(), context.CancellationToken);

                if (!publish.IsSuccess)
                    throw new PermanentJobException($"MQTT broker refused message {i}: {publish.ReasonCode} {publish.ReasonString} ({result.Published} of {messages.Count} published).");

                result.Messages.Add(new PublishedMessage { Index = i, Id = message.MessageId });
                result.Published++;
            }
        }
        finally
        {
            if (client.IsConnected)
                await client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().Build(), CancellationToken.None);
        }

        context.LogInformation($"MQTT broker took {result.Published} message(s)");

        return result;
    }
}

/// <summary>
/// MQTT settings.
/// </summary>
public static class MqttSettings
{
    /// <summary>
    /// Protocol version from "3.1.1", "311", "5" or "5.0". Empty is 5.
    /// </summary>
    public static MqttProtocolVersion ParseVersion(string version) => version?.Trim() switch
    {
        null or "" or "5" or "5.0" or "500" => MqttProtocolVersion.V500,
        "3.1.1" or "311" or "4" => MqttProtocolVersion.V311,
        "3.1" or "310" or "3" => MqttProtocolVersion.V310,
        _ => throw new PermanentJobException($"MQTT ProtocolVersion '{version}' is not one of 3.1, 3.1.1 or 5.")
    };
}

/// <summary>
/// Adds entries to a Redis stream (Kestra redis stream add / XADD). Uses its own connection, never Milvaion's Redis.
/// </summary>
public class RedisStreamAddJob(IOptions<MessagingWorkerOptions> options) : IAsyncJobWithResult<RedisStreamAddJobData, PublishResult>
{
    private readonly MessagingWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<PublishResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<RedisStreamAddJobData>() ?? throw new PermanentJobException("RedisStreamAddJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.Stream))
            throw new PermanentJobException("Stream is required.");

        var messages = MessageMapper.Collect(data, _options);
        var connection = ConnectionResolver.Resolve("Redis", _options.Redis, data.ConnectionName, data.Connection, _options.AllowInlineConnections);

        if (string.IsNullOrWhiteSpace(connection.ConnectionString))
            throw new PermanentJobException("Redis connection has no ConnectionString.");

        context.LogInformation($"Adding {messages.Count} entr(y/ies) to Redis stream '{data.Stream}'");

        var configuration = ConfigurationOptions.Parse(connection.ConnectionString);
        configuration.ClientName = "milvaion-messaging-worker";
        configuration.AbortOnConnectFail = true;

        await using var redis = await ConnectionMultiplexer.ConnectAsync(configuration);
        var database = redis.GetDatabase(connection.Database ?? -1);
        var result = new PublishResult { Transport = "RedisStream", Destination = data.Stream };

        for (var i = 0; i < messages.Count; i++)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            var fields = RedisStreamMapping.ToFields(messages[i], i, data.BodyField);
            var id = await database.StreamAddAsync(data.Stream, fields, maxLength: data.MaxLength is > 0 ? (int)Math.Min(data.MaxLength.Value, int.MaxValue) : null, useApproximateMaxLength: true);

            result.Messages.Add(new PublishedMessage { Index = i, Id = id.ToString() });
            result.Published++;
        }

        context.LogInformation($"Redis added {result.Published} entr(y/ies)");

        return result;
    }
}

/// <summary>
/// Mapping of messages to Redis stream entries.
/// </summary>
public static class RedisStreamMapping
{
    /// <summary>
    /// Entry fields: the body under <paramref name="bodyField"/>, then key, content type, ids and headers. A header with the
    /// body field's name is refused.
    /// </summary>
    public static NameValueEntry[] ToFields(OutgoingMessage message, int index, string bodyField)
    {
        bodyField = string.IsNullOrWhiteSpace(bodyField) ? "body" : bodyField.Trim();

        var fields = new List<NameValueEntry> { new(bodyField, MessageMapper.GetBody(message, index)) };

        if (!string.IsNullOrEmpty(message.Key))
            fields.Add(new("key", message.Key));

        foreach (var (name, value) in MessageMapper.BuildHeaders(message, contentTypeAsHeader: true, idsAsHeaders: true))
        {
            if (name.Equals(bodyField, StringComparison.OrdinalIgnoreCase) || (name.Equals("key", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(message.Key)))
                throw new PermanentJobException($"Message {index}: header '{name}' clashes with the '{(name.Equals(bodyField, StringComparison.OrdinalIgnoreCase) ? bodyField : "key")}' field.");

            fields.Add(new(name, value));
        }

        return [.. fields];
    }
}
