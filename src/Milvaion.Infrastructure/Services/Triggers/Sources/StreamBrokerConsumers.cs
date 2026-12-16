using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Google.Api.Gax;
using Google.Api.Gax.Grpc;
using Google.Apis.Auth.OAuth2;
using Google.Cloud.PubSub.V1;
using Grpc.Core;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using MQTTnet;
using MQTTnet.Packets;
using MQTTnet.Protocol;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using StackExchange.Redis;
using System.Buffers;
using Encoding = System.Text.Encoding;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Triggers.Sources;

/// <summary>
/// MQTT (3.1.1 and 5, MQTTnet): a persistent session under the trigger's client id, so messages of QoS 1 and 2 that
/// arrive while the trigger is away are kept by the broker. A message is acknowledged (PUBACK or PUBCOMP) once its run
/// is created; one given back is received again from here, and by the broker after a reconnect when it was not
/// acknowledged. QoS 0 messages are delivered at most once.
/// </summary>
internal sealed class MqttConsumer : IQueueTriggerConsumer
{
    private readonly IMqttClient _client;
    private readonly QueueTriggerConfig _config;
    private readonly PushBuffer _buffer;

    private MqttConsumer(IMqttClient client, QueueTriggerConfig config)
    {
        _client = client;
        _config = config;
        _buffer = new PushBuffer(Math.Max(100, config.BatchSize * 10), dropWhenFull: config.Qos == 0);
    }

    public static async Task<MqttConsumer> CreateAsync(QueueTriggerConfig config, string password, string clientId, bool allowPrivate, CancellationToken cancellationToken)
    {
        var url = new Uri(config.Url);
        var tls = url.Scheme.Equals("mqtts", StringComparison.OrdinalIgnoreCase);

        await TriggerNetwork.ResolveAsync(url.Host, allowPrivate, cancellationToken);

        var options = new MqttClientOptionsBuilder()
            .WithTcpServer(url.Host, url.IsDefaultPort || url.Port <= 0 ? (tls ? 8883 : 1883) : url.Port)
            .WithClientId(clientId)
            .WithProtocolVersion(MQTTnet.Formatter.MqttProtocolVersion.V500)
            .WithCleanStart(false)
            .WithSessionExpiryInterval(7 * 24 * 3600)
            .WithReceiveMaximum((ushort)Math.Clamp(config.BatchSize * 10, 10, 1000))
            .WithTimeout(TimeSpan.FromSeconds(30));

        if (config.Username != null)
            options = options.WithCredentials(config.Username, password);

        if (tls)
            options = options.WithTlsOptions(o => o.UseTls());

        var client = new MqttClientFactory().CreateMqttClient();
        var consumer = new MqttConsumer(client, config);

        client.ApplicationMessageReceivedAsync += consumer.OnMessageAsync;

        try
        {
            var connected = await client.ConnectAsync(options.Build(), cancellationToken);

            if (connected.ResultCode != MqttClientConnectResultCode.Success)
                throw new EventTriggerException($"The MQTT broker refused the connection: {connected.ResultCode} {connected.ReasonString}".TrimEnd());

            var subscribed = await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder()
                                                             .WithTopicFilter(f => f.WithTopic(config.Queue).WithQualityOfServiceLevel((MqttQualityOfServiceLevel)config.Qos))
                                                             .Build(), cancellationToken);

            if (subscribed.Items.FirstOrDefault() is { } item && (int)item.ResultCode > 2)
                throw new EventTriggerException($"The MQTT broker refused the subscription to '{config.Queue}': {item.ResultCode}.");

            return consumer;
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or EventTriggerException))
        {
            client.Dispose();

            throw new EventTriggerException($"The MQTT broker cannot be reached or refused the connection: {ex.Message}");
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private async Task OnMessageAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        // Acknowledged once the run is created; the broker sends no more than the receive maximum meanwhile.
        e.AutoAcknowledge = false;

        var message = e.ApplicationMessage;
        var headers = new Dictionary<string, string> { ["topic"] = message.Topic };

        foreach (var property in message.UserProperties ?? [])
            headers[property.Name] = property.ReadValueAsString();

        if (!string.IsNullOrEmpty(message.ContentType))
            headers["content-type"] = message.ContentType;

        // An id only for QoS 1 and 2: a QoS 0 message has none, and is not delivered twice.
        var id = message.QualityOfServiceLevel == MqttQualityOfServiceLevel.AtMostOnce ? null : $"{message.Topic}:{e.PacketIdentifier}:{Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(message.Payload.ToArray()))[..16]}";

        await _buffer.WriteAsync(new QueueMessage(id, message.Payload.ToArray(), headers, e), CancellationToken.None);

        if (message.QualityOfServiceLevel == MqttQualityOfServiceLevel.AtMostOnce)
            await e.AcknowledgeAsync(CancellationToken.None);
    }

    public Task<IReadOnlyList<QueueMessage>> ReceiveAsync(int max, TimeSpan wait, CancellationToken cancellationToken)
    {
        if (!_client.IsConnected)
            throw new EventTriggerException("The connection to the MQTT broker was lost.");

        return _buffer.ReceiveAsync(max, wait, cancellationToken);
    }

    public async Task AckAsync(QueueMessage message, CancellationToken cancellationToken)
    {
        var received = (MqttApplicationMessageReceivedEventArgs)message.Native;

        if (received.ApplicationMessage.QualityOfServiceLevel != MqttQualityOfServiceLevel.AtMostOnce)
            await received.AcknowledgeAsync(cancellationToken);
    }

    public Task NackAsync(QueueMessage message, CancellationToken cancellationToken)
    {
        _buffer.GiveBack(message);
        return Task.CompletedTask;
    }

    public Task<(string, IReadOnlyList<QueueMessage>)> DescribeAsync(int max, CancellationToken cancellationToken)
        => Task.FromResult<(string, IReadOnlyList<QueueMessage>)>(($"Connected to the MQTT broker and subscribed to '{_config.Queue}' with QoS {_config.Qos}.", []));

    public async ValueTask DisposeAsync()
    {
        _buffer.Complete();

        try
        {
            if (_client.IsConnected)
                await _client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().WithSessionExpiryInterval(7 * 24 * 3600).Build());
        }
        catch (Exception)
        {
            // Closing only. Messages not acknowledged come again with the session.
        }

        _client.Dispose();
    }
}

/// <summary>
/// NATS. With a stream: a durable JetStream pull consumer whose messages are acknowledged once their run is created and
/// given back with a NAK. Without one: a core NATS subscription (with a queue group when one is named), at most once.
/// </summary>
internal sealed class NatsConsumer : IQueueTriggerConsumer
{
    private readonly NatsConnection _connection;
    private readonly QueueTriggerConfig _config;
    private readonly INatsJSConsumer _jetStream;
    private readonly INatsSub<byte[]> _subscription;

    private NatsConsumer(NatsConnection connection, QueueTriggerConfig config, INatsJSConsumer jetStream, INatsSub<byte[]> subscription)
    {
        _connection = connection;
        _config = config;
        _jetStream = jetStream;
        _subscription = subscription;
    }

    public static async Task<NatsConsumer> CreateAsync(QueueTriggerConfig config, string secret, string defaultName, bool allowPrivate, CancellationToken cancellationToken)
    {
        foreach (var server in config.Url.Split(','))
            await TriggerNetwork.ResolveAsync(new Uri(server).Host, allowPrivate, cancellationToken);

        var auth = NatsAuthOpts.Default;

        if (config.Username != null)
            auth = auth with { Username = config.Username, Password = secret };
        else if (secret != null)
            auth = auth with { Token = secret };

        var connection = new NatsConnection(NatsOpts.Default with
        {
            Url = config.Url,
            Name = "milvaion-trigger",
            AuthOpts = auth,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            MaxReconnectRetry = 0,
        });

        try
        {
            await connection.ConnectAsync();

            if (config.Stream == null)
            {
                var subscription = await connection.SubscribeCoreAsync<byte[]>(config.Queue, config.GroupId, cancellationToken: cancellationToken);

                return new NatsConsumer(connection, config, null, subscription);
            }

            var js = new NatsJSContext(connection);
            var name = config.GroupId ?? defaultName;

            // Durable, so the position survives the trigger; a new consumer starts with messages that come after it.
            var consumer = await js.CreateOrUpdateConsumerAsync(config.Stream, new ConsumerConfig(name)
            {
                DurableName = name,
                FilterSubject = config.Queue,
                AckPolicy = ConsumerConfigAckPolicy.Explicit,
                DeliverPolicy = ConsumerConfigDeliverPolicy.New,
                AckWait = TimeSpan.FromMinutes(1),
            }, cancellationToken);

            return new NatsConsumer(connection, config, consumer, null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await connection.DisposeAsync();

            throw new EventTriggerException(ex switch
            {
                NatsJSApiException api when api.Error.Code == 404 => $"The JetStream stream '{config.Stream}' does not exist.",
                NatsJSApiException api => $"JetStream refused the consumer: {api.Error.Description}",
                _ => $"NATS cannot be reached: {ex.Message}",
            });
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    public async Task<IReadOnlyList<QueueMessage>> ReceiveAsync(int max, TimeSpan wait, CancellationToken cancellationToken)
    {
        if (_jetStream == null)
        {
            var messages = new List<QueueMessage>();

            while (messages.Count < max && _subscription.Msgs.TryRead(out var ready))
                messages.Add(ToMessage(ready.Subject, ready.Data, ready.Headers, null, null));

            if (messages.Count > 0)
                return messages;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(wait);

            try
            {
                if (!await _subscription.Msgs.WaitToReadAsync(timeout.Token))
                    throw new EventTriggerException("The NATS subscription ended.");
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return messages;
            }

            while (messages.Count < max && _subscription.Msgs.TryRead(out var msg))
                messages.Add(ToMessage(msg.Subject, msg.Data, msg.Headers, null, null));

            return messages;
        }

        try
        {
            var messages = new List<QueueMessage>();

            await foreach (var msg in _jetStream.FetchAsync<byte[]>(new NatsJSFetchOpts { MaxMsgs = max, Expires = wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait }, cancellationToken: cancellationToken))
                messages.Add(ToMessage(msg.Subject, msg.Data, msg.Headers, msg.Metadata is { } meta ? $"{meta.Stream}:{meta.Sequence.Stream}" : null, msg));

            return messages;
        }
        catch (NatsJSException ex)
        {
            throw new EventTriggerException($"JetStream could not be read: {ex.Message}");
        }
    }

    private static QueueMessage ToMessage(string subject, byte[] data, NatsHeaders natsHeaders, string id, object native)
    {
        var headers = new Dictionary<string, string> { ["subject"] = subject };

        foreach (var (name, values) in natsHeaders ?? [])
            headers[name] = values.ToString();

        return new QueueMessage(id, data ?? [], headers, native);
    }

    public async Task AckAsync(QueueMessage message, CancellationToken cancellationToken)
    {
        if (message.Native is NatsJSMsg<byte[]> msg)
            await msg.AckAsync(cancellationToken: cancellationToken);
    }

    public async Task NackAsync(QueueMessage message, CancellationToken cancellationToken)
    {
        if (message.Native is NatsJSMsg<byte[]> msg)
            await msg.NakAsync(cancellationToken: cancellationToken);
    }

    public async Task<(string, IReadOnlyList<QueueMessage>)> DescribeAsync(int max, CancellationToken cancellationToken)
    {
        if (_jetStream == null)
            return ($"Connected to NATS and subscribed to '{_config.Queue}'{(_config.GroupId == null ? string.Empty : $" in the queue group '{_config.GroupId}'")}. Core NATS delivers at most once.", []);

        await _jetStream.RefreshAsync(cancellationToken);

        return ($"The JetStream consumer '{_jetStream.Info.Name}' of '{_config.Stream}' has {_jetStream.Info.NumPending} message(s) waiting.", []);
    }

    public async ValueTask DisposeAsync()
    {
        if (_subscription != null)
            await _subscription.DisposeAsync();

        await _connection.DisposeAsync();
    }
}

/// <summary>
/// Redis Streams: a consumer group (made at the end of the stream when it is not there) read with XREADGROUP. An entry is
/// acknowledged with XACK once its run is created. Entries given back, and entries left pending by an instance that
/// stopped, are read again from the pending list first.
/// </summary>
/// <remarks>
/// The body of an entry with one field is that field's value; of an entry with more, a JSON object of its fields.
/// </remarks>
internal sealed class RedisStreamConsumer(ConnectionMultiplexer redis, QueueTriggerConfig config, string group) : IQueueTriggerConsumer
{
    private const string _consumerName = "milvaion";

    private readonly IDatabase _db = redis.GetDatabase();

    // Pending entries are read first: those of a previous run of the trigger, and those given back.
    private bool _readPending = true;

    public static async Task<RedisStreamConsumer> CreateAsync(QueueTriggerConfig config, string connection, string defaultGroup, bool allowPrivate, CancellationToken cancellationToken)
    {
        ConfigurationOptions options;

        try
        {
            options = ParseConnection(connection);
        }
        catch (ArgumentException)
        {
            throw new EventTriggerException("The connection secret of a Redis Streams trigger must be a Redis connection string (host:6379,password=…) or a redis:// address.");
        }

        foreach (var endpoint in options.EndPoints)
        {
            var host = endpoint switch
            {
                System.Net.DnsEndPoint dns => dns.Host,
                System.Net.IPEndPoint ip => ip.Address.ToString(),
                _ => null,
            };

            if (host != null)
                await TriggerNetwork.ResolveAsync(host, allowPrivate, cancellationToken);
        }

        options.AbortOnConnectFail = true;
        options.ClientName = "milvaion-trigger";
        options.ConnectTimeout = 15_000;

        ConnectionMultiplexer redis;

        try
        {
            redis = await ConnectionMultiplexer.ConnectAsync(options);
        }
        catch (RedisException ex)
        {
            throw new EventTriggerException($"Redis cannot be reached: {ex.Message}");
        }

        var name = config.GroupId ?? defaultGroup;

        try
        {
            await redis.GetDatabase().StreamCreateConsumerGroupAsync(config.Queue, name, StreamPosition.NewMessages, createStream: true);
        }
        catch (RedisServerException ex) when (ex.Message.StartsWith("BUSYGROUP", StringComparison.Ordinal))
        {
            // The group is there.
        }
        catch (RedisException ex)
        {
            await redis.DisposeAsync();
            throw new EventTriggerException($"The consumer group of '{config.Queue}' could not be made: {ex.Message}");
        }

        return new RedisStreamConsumer(redis, config, name);
    }

    /// <summary>
    /// Connection options from a connection string or a redis:// / rediss:// address.
    /// </summary>
    public static ConfigurationOptions ParseConnection(string connection)
    {
        if (string.IsNullOrWhiteSpace(connection))
            throw new ArgumentException("Empty.");

        if (!Uri.TryCreate(connection, UriKind.Absolute, out var uri) || uri.Scheme is not ("redis" or "rediss"))
            return ConfigurationOptions.Parse(connection);

        var options = new ConfigurationOptions { Ssl = uri.Scheme == "rediss" };
        options.EndPoints.Add(uri.Host, uri.IsDefaultPort || uri.Port <= 0 ? 6379 : uri.Port);

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var parts = uri.UserInfo.Split(':', 2);

            if (parts.Length == 2)
            {
                if (parts[0].Length > 0)
                    options.User = Uri.UnescapeDataString(parts[0]);

                options.Password = Uri.UnescapeDataString(parts[1]);
            }
            else
            {
                options.Password = Uri.UnescapeDataString(parts[0]);
            }
        }

        if (uri.AbsolutePath.Trim('/') is { Length: > 0 } database && int.TryParse(database, out var index))
            options.DefaultDatabase = index;

        return options;
    }

    public async Task<IReadOnlyList<QueueMessage>> ReceiveAsync(int max, TimeSpan wait, CancellationToken cancellationToken)
    {
        var until = DateTime.UtcNow + wait;

        try
        {
            while (true)
            {
                StreamEntry[] entries;

                if (_readPending)
                {
                    entries = await _db.StreamReadGroupAsync(config.Queue, group, _consumerName, "0-0", max);

                    if (entries.Length == 0)
                        _readPending = false;
                }
                else
                {
                    entries = await _db.StreamReadGroupAsync(config.Queue, group, _consumerName, StreamPosition.NewMessages, max);
                }

                if (entries.Length > 0)
                    return [.. entries.Select(ToMessage)];

                if (!_readPending && DateTime.UtcNow >= until)
                    return [];

                if (!_readPending)
                    await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
            }
        }
        catch (RedisServerException ex) when (ex.Message.StartsWith("NOGROUP", StringComparison.Ordinal))
        {
            throw new EventTriggerException($"The consumer group '{group}' of '{config.Queue}' was removed.");
        }
        catch (RedisException ex)
        {
            throw new EventTriggerException($"Redis could not be read: {ex.Message}");
        }
    }

    private QueueMessage ToMessage(StreamEntry entry)
    {
        byte[] body;

        if (entry.Values.Length == 1)
        {
            body = (byte[])entry.Values[0].Value ?? [];
        }
        else
        {
            var fields = new JsonObject();

            foreach (var value in entry.Values)
                fields[value.Name.ToString()] = value.Value.ToString();

            body = Encoding.UTF8.GetBytes(fields.ToJsonString());
        }

        var headers = new Dictionary<string, string> { ["stream"] = config.Queue };

        if (entry.Values.Length == 1)
            headers["field"] = entry.Values[0].Name.ToString();

        return new QueueMessage(entry.Id.ToString(), body, headers, entry.Id);
    }

    public async Task AckAsync(QueueMessage message, CancellationToken cancellationToken) => await _db.StreamAcknowledgeAsync(config.Queue, group, (RedisValue)message.Native);

    public Task NackAsync(QueueMessage message, CancellationToken cancellationToken)
    {
        // It stays pending, and pending entries are read again first.
        _readPending = true;
        return Task.CompletedTask;
    }

    public async Task<(string, IReadOnlyList<QueueMessage>)> DescribeAsync(int max, CancellationToken cancellationToken)
    {
        try
        {
            var length = await _db.StreamLengthAsync(config.Queue);
            var groups = await _db.StreamGroupInfoAsync(config.Queue);
            var info = groups.FirstOrDefault(g => g.Name == group);

            return ($"The stream '{config.Queue}' has {length} entr{(length == 1 ? "y" : "ies")}; the group '{group}' has {info.PendingMessageCount} pending and {info.Lag?.ToString() ?? "an unknown number of"} unread.", []);
        }
        catch (RedisException ex)
        {
            throw new EventTriggerException($"Redis cannot be read: {ex.Message}");
        }
    }

    public async ValueTask DisposeAsync() => await redis.DisposeAsync();
}

/// <summary>
/// Google Cloud Pub/Sub: synchronous pull from a subscription. A message is acknowledged once its run is created and
/// given back by setting its ack deadline to zero. Messages that are not acknowledged in the subscription's ack deadline
/// come again; their id keeps them from starting a second run.
/// </summary>
internal sealed class PubSubConsumer(SubscriberServiceApiClient client, SubscriptionName subscription) : IQueueTriggerConsumer
{
    public static async Task<PubSubConsumer> CreateAsync(QueueTriggerConfig config, string keyJson, bool allowPrivate, CancellationToken cancellationToken)
    {
        var builder = new SubscriberServiceApiClientBuilder();

        if (config.ServiceUrl != null)
        {
            var endpoint = new Uri(config.ServiceUrl);

            await TriggerNetwork.ResolveAsync(endpoint.Host, allowPrivate, cancellationToken);

            builder.Endpoint = $"{endpoint.Host}:{(endpoint.IsDefaultPort ? (endpoint.Scheme == "https" ? 443 : 80) : endpoint.Port)}";

            if (endpoint.Scheme == "http")
                builder.ChannelCredentials = ChannelCredentials.Insecure;
            else if (keyJson != null)
                builder.GoogleCredential = ReadKey(keyJson);
        }
        else
        {
            builder.GoogleCredential = ReadKey(keyJson);
        }

        var name = config.Queue.StartsWith("projects/", StringComparison.Ordinal)
            ? SubscriptionName.Parse(config.Queue)
            : SubscriptionName.FromProjectSubscription(config.ProjectId, config.Queue);

        return new PubSubConsumer(await builder.BuildAsync(cancellationToken), name);
    }

    private static GoogleCredential ReadKey(string keyJson)
    {
        try
        {
            return CredentialFactory.FromJson<ServiceAccountCredential>(keyJson).ToGoogleCredential().CreateScoped(SubscriberServiceApiClient.DefaultScopes);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or Newtonsoft.Json.JsonException)
        {
            throw new EventTriggerException("The connection secret of a Pub/Sub trigger must be the JSON key of a service account.");
        }
    }

    public async Task<IReadOnlyList<QueueMessage>> ReceiveAsync(int max, TimeSpan wait, CancellationToken cancellationToken)
    {
        try
        {
            var response = await client.PullAsync(new PullRequest { SubscriptionAsSubscriptionName = subscription, MaxMessages = max },
                                                  CallSettings.FromCancellationToken(cancellationToken).WithExpiration(Google.Api.Gax.Expiration.FromTimeout(wait < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : wait)));

            return [.. response.ReceivedMessages.Select(m =>
            {
                var headers = new Dictionary<string, string>(m.Message.Attributes);

                if (!string.IsNullOrEmpty(m.Message.OrderingKey))
                    headers["orderingKey"] = m.Message.OrderingKey;

                return new QueueMessage(m.Message.MessageId, m.Message.Data.ToByteArray(), headers, m.AckId);
            })];
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.DeadlineExceeded && !cancellationToken.IsCancellationRequested)
        {
            return [];
        }
        catch (RpcException ex) when (ex.StatusCode is not StatusCode.Cancelled)
        {
            throw new EventTriggerException(ex.StatusCode == StatusCode.NotFound
                ? $"The subscription '{subscription}' does not exist."
                : $"Pub/Sub could not be read: {ex.Status.Detail}");
        }
    }

    public async Task AckAsync(QueueMessage message, CancellationToken cancellationToken)
        => await client.AcknowledgeAsync(subscription, [(string)message.Native], cancellationToken);

    public async Task NackAsync(QueueMessage message, CancellationToken cancellationToken)
        => await client.ModifyAckDeadlineAsync(subscription, [(string)message.Native], 0, cancellationToken);

    public async Task<(string, IReadOnlyList<QueueMessage>)> DescribeAsync(int max, CancellationToken cancellationToken)
    {
        try
        {
            var info = await client.GetSubscriptionAsync(subscription, cancellationToken);

            return ($"The subscription '{info.SubscriptionName.SubscriptionId}' of the topic '{info.TopicAsTopicName?.TopicId ?? info.Topic}' can be read; its ack deadline is {info.AckDeadlineSeconds} s.", []);
        }
        catch (RpcException ex)
        {
            throw new EventTriggerException(ex.StatusCode == StatusCode.NotFound
                ? $"The subscription '{subscription}' does not exist."
                : $"Pub/Sub cannot be read: {ex.Status.Detail}");
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
