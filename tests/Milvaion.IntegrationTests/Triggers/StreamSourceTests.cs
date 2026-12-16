using Azure.Storage.Blobs;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Google.Cloud.PubSub.V1;
using Google.Protobuf;
using Grpc.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Triggers;
using Milvaion.Infrastructure.Services.Triggers.Sources;
using MQTTnet;
using MQTTnet.Protocol;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using StackExchange.Redis;
using System.Collections.Concurrent;
using System.Net.WebSockets;
using Encoding = System.Text.Encoding;
using System.Text.Json.Nodes;
using Testcontainers.Redis;

namespace Milvaion.IntegrationTests.Triggers;

/// <summary>
/// Helpers of the tests of stream trigger sources against real brokers.
/// </summary>
internal static class StreamSource
{
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

    /// <summary>The settings, checked like the API checks them.</summary>
    public static T Config<T>(WorkflowTriggerKind kind, string json) where T : EventTriggerConfig
    {
        var config = EventTriggerConfig.Parse(kind, JsonNode.Parse(json), out var errors);

        errors.Should().BeEmpty();

        return (T)config;
    }

    /// <summary>Receives until <paramref name="count"/> messages came, or the time is up.</summary>
    public static async Task<List<QueueMessage>> ReceiveAsync(IQueueTriggerConsumer consumer, int count, TimeSpan? within = null)
    {
        var received = new List<QueueMessage>();
        var deadline = DateTime.UtcNow + (within ?? Wait);

        while (received.Count < count && DateTime.UtcNow < deadline)
            received.AddRange(await consumer.ReceiveAsync(count - received.Count, TimeSpan.FromSeconds(1), CancellationToken.None));

        return received;
    }

    public static string Text(QueueMessage message) => Encoding.UTF8.GetString(message.Body);

    public static IContainer Container(string image, int port, string ready, params string[] command)
    {
        var builder = new ContainerBuilder(image)
            .WithPortBinding(port, assignRandomHostPort: true)
            .WithWaitStrategy(DotNet.Testcontainers.Builders.Wait.ForUnixContainer().UntilMessageIsLogged(ready))
            .WithCleanUp(true);

        return (command.Length > 0 ? builder.WithCommand(command) : builder).Build();
    }
}

#region MQTT

public sealed class MosquittoFixture : IAsyncLifetime
{
    public IContainer Container { get; } = StreamSource.Container("eclipse-mosquitto:2", 1883, "running", "mosquitto", "-c", "/mosquitto-no-auth.conf");

    public string Host => Container.Hostname;

    public int Port => Container.GetMappedPublicPort(1883);

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();
}

[Trait("Trigger Sources", "MQTT on a real broker.")]
public class MqttSourceTests(MosquittoFixture broker) : IClassFixture<MosquittoFixture>
{
    private async Task PublishAsync(string topic, string payload)
    {
        using var client = new MqttClientFactory().CreateMqttClient();

        await client.ConnectAsync(new MqttClientOptionsBuilder().WithTcpServer(broker.Host, broker.Port).WithProtocolVersion(MQTTnet.Formatter.MqttProtocolVersion.V500).Build());
        await client.PublishAsync(new MqttApplicationMessageBuilder().WithTopic(topic).WithPayload(payload).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce).Build());
        await client.DisconnectAsync();
    }

    private QueueTriggerConfig Settings(string topic) => StreamSource.Config<QueueTriggerConfig>(WorkflowTriggerKind.Queue, $$"""{"broker":"mqtt","url":"mqtt://{{broker.Host}}:{{broker.Port}}","queue":"{{topic}}","qos":1}""");

    [Fact]
    public async Task Messages_ShouldArrive_BeGivenBackOnNack_AndWaitForTheTriggerWhileItIsAway()
    {
        var topic = $"orders/{Guid.NewGuid():N}";
        var clientId = $"milvaion-test-{Guid.NewGuid():N}";
        var settings = Settings(topic + "/#");

        var consumer = await MqttConsumer.CreateAsync(settings, null, clientId, true, CancellationToken.None);

        await PublishAsync($"{topic}/1", """{"id":1}""");
        await PublishAsync($"{topic}/2", """{"id":2}""");

        var first = await StreamSource.ReceiveAsync(consumer, 2);

        first.Select(StreamSource.Text).Should().BeEquivalentTo(["""{"id":1}""", """{"id":2}"""]);
        first[0].Headers["topic"].Should().StartWith(topic);

        // A message whose run could not start comes again.
        await consumer.NackAsync(first[0], CancellationToken.None);
        await consumer.AckAsync(first[1], CancellationToken.None);

        var again = await StreamSource.ReceiveAsync(consumer, 1);

        again.Should().ContainSingle().Which.Id.Should().Be(first[0].Id);
        await consumer.AckAsync(again[0], CancellationToken.None);

        var (description, _) = await consumer.DescribeAsync(5, CancellationToken.None);

        description.Should().Contain(topic);

        // While the trigger is away the broker keeps its messages for its session.
        await consumer.DisposeAsync();
        await PublishAsync($"{topic}/3", """{"id":3}""");

        await using var back = await MqttConsumer.CreateAsync(settings, null, clientId, true, CancellationToken.None);
        var kept = await StreamSource.ReceiveAsync(back, 1);

        kept.Select(StreamSource.Text).Should().Equal("""{"id":3}""");
    }

    [Fact]
    public async Task ABrokerThatIsNotThere_ShouldFailClearly()
    {
        var settings = StreamSource.Config<QueueTriggerConfig>(WorkflowTriggerKind.Queue, """{"broker":"mqtt","url":"mqtt://127.0.0.1:1","queue":"a"}""");

        var connect = () => MqttConsumer.CreateAsync(settings, null, "nobody", true, CancellationToken.None);

        await connect.Should().ThrowAsync<EventTriggerException>();
    }
}

#endregion

#region NATS

public sealed class NatsFixture : IAsyncLifetime
{
    public IContainer Container { get; } = StreamSource.Container("nats:2-alpine", 4222, "Server is ready", "-js");

    public string Url => $"nats://{Container.Hostname}:{Container.GetMappedPublicPort(4222)}";

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();
}

[Trait("Trigger Sources", "NATS and JetStream on a real server.")]
public class NatsSourceTests(NatsFixture nats) : IClassFixture<NatsFixture>
{
    [Fact]
    public async Task CoreSubjects_ShouldDeliverWhatIsPublishedWhileSubscribed()
    {
        var subject = $"events{Guid.NewGuid():N}";
        var settings = StreamSource.Config<QueueTriggerConfig>(WorkflowTriggerKind.Queue, $$"""{"broker":"nats","url":"{{nats.Url}}","queue":"{{subject}}.*"}""");

        await using var consumer = await NatsConsumer.CreateAsync(settings, null, "milvaion-test", true, CancellationToken.None);
        await using var publisher = new NatsConnection(new NatsOpts { Url = nats.Url });

        await publisher.PublishAsync($"{subject}.created", Encoding.UTF8.GetBytes("""{"id":7}"""));

        var received = await StreamSource.ReceiveAsync(consumer, 1);

        received.Should().ContainSingle();
        StreamSource.Text(received[0]).Should().Be("""{"id":7}""");
        received[0].Headers["subject"].Should().Be($"{subject}.created");
    }

    [Fact]
    public async Task JetStream_ShouldKeepItsPlace_AndRedeliverWhatWasNotAcknowledged()
    {
        var stream = $"ORDERS{Guid.NewGuid():N}"[..20];
        var subject = stream.ToLowerInvariant();

        await using var publisher = new NatsConnection(new NatsOpts { Url = nats.Url });
        var js = new NatsJSContext(publisher);

        await js.CreateStreamAsync(new StreamConfig(stream, [$"{subject}.>"]));

        var settings = StreamSource.Config<QueueTriggerConfig>(WorkflowTriggerKind.Queue, $$"""{"broker":"nats","url":"{{nats.Url}}","queue":"{{subject}}.>","stream":"{{stream}}"}""");
        var consumer = await NatsConsumer.CreateAsync(settings, null, "milvaion-test", true, CancellationToken.None);

        await js.PublishAsync($"{subject}.1", Encoding.UTF8.GetBytes("one"));
        await js.PublishAsync($"{subject}.2", Encoding.UTF8.GetBytes("two"));

        var first = await StreamSource.ReceiveAsync(consumer, 2);

        first.Select(StreamSource.Text).Should().Equal("one", "two");

        await consumer.AckAsync(first[0], CancellationToken.None);
        await consumer.NackAsync(first[1], CancellationToken.None);

        var again = await StreamSource.ReceiveAsync(consumer, 1);

        again.Select(StreamSource.Text).Should().Equal("two");
        await consumer.AckAsync(again[0], CancellationToken.None);

        // The durable consumer goes on after the trigger was away.
        await consumer.DisposeAsync();
        await js.PublishAsync($"{subject}.3", Encoding.UTF8.GetBytes("three"));

        await using var back = await NatsConsumer.CreateAsync(settings, null, "milvaion-test", true, CancellationToken.None);
        var (description, _) = await back.DescribeAsync(5, CancellationToken.None);

        description.Should().Contain(stream);

        var kept = await StreamSource.ReceiveAsync(back, 1);

        kept.Select(StreamSource.Text).Should().Equal("three");
    }
}

#endregion

#region Redis Streams

public sealed class RedisStreamFixture : IAsyncLifetime
{
    public RedisContainer Container { get; } = new RedisBuilder("redis:7-alpine").WithCleanUp(true).Build();

    public string Connection => Container.GetConnectionString();

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();
}

[Trait("Trigger Sources", "Redis Streams on a real server.")]
public class RedisStreamSourceTests(RedisStreamFixture redis) : IClassFixture<RedisStreamFixture>
{
    [Fact]
    public async Task UnacknowledgedEntries_ShouldBeReadAgain_AfterARestart()
    {
        var key = $"events:{Guid.NewGuid():N}";
        var settings = StreamSource.Config<QueueTriggerConfig>(WorkflowTriggerKind.Queue, $$"""{"broker":"redisStreams","connectionSecret":"redis","queue":"{{key}}"}""");

        await using var connection = await ConnectionMultiplexer.ConnectAsync(redis.Connection);
        var db = connection.GetDatabase();

        // The group starts at the end of the stream: what was there before is not read.
        await db.StreamAddAsync(key, "body", "old");

        var consumer = await RedisStreamConsumer.CreateAsync(settings, redis.Connection, "milvaion-test", true, CancellationToken.None);

        await db.StreamAddAsync(key, "body", """{"id":1}""");
        await db.StreamAddAsync(key, [new NameValueEntry("a", "1"), new NameValueEntry("b", "2")]);

        var first = await StreamSource.ReceiveAsync(consumer, 2);

        first.Should().HaveCount(2);
        StreamSource.Text(first[0]).Should().Be("""{"id":1}""");
        JsonNode.Parse(StreamSource.Text(first[1]))!["b"]!.GetValue<string>().Should().Be("2");

        await consumer.AckAsync(first[0], CancellationToken.None);
        await consumer.DisposeAsync();

        // The second was never acknowledged, so it comes again.
        var back = await RedisStreamConsumer.CreateAsync(settings, redis.Connection, "milvaion-test", true, CancellationToken.None);
        var again = await StreamSource.ReceiveAsync(back, 1);

        again.Should().ContainSingle().Which.Id.Should().Be(first[1].Id);
        await back.AckAsync(again[0], CancellationToken.None);
        await back.DisposeAsync();

        await using var last = await RedisStreamConsumer.CreateAsync(settings, redis.Connection, "milvaion-test", true, CancellationToken.None);

        (await StreamSource.ReceiveAsync(last, 1, TimeSpan.FromSeconds(3))).Should().BeEmpty();
    }
}

#endregion

#region Google Pub/Sub

public sealed class PubSubEmulatorFixture : IAsyncLifetime
{
    public const string Project = "milvaion-test";

    public IContainer Container { get; } = StreamSource.Container("gcr.io/google.com/cloudsdktool/google-cloud-cli:emulators", 8085, "Server started",
        "gcloud", "beta", "emulators", "pubsub", "start", "--host-port=0.0.0.0:8085", $"--project={Project}");

    public string Endpoint => $"{Container.Hostname}:{Container.GetMappedPublicPort(8085)}";

    public Task InitializeAsync() => Container.StartAsync();

    public Task DisposeAsync() => Container.DisposeAsync().AsTask();
}

[Trait("Trigger Sources", "Google Pub/Sub on its emulator.")]
public class PubSubSourceTests(PubSubEmulatorFixture emulator) : IClassFixture<PubSubEmulatorFixture>
{
    [Fact]
    public async Task Messages_ShouldArrive_AndComeAgainWhenNotAcknowledged()
    {
        var topic = TopicName.FromProjectTopic(PubSubEmulatorFixture.Project, $"orders-{Guid.NewGuid():N}");
        var subscription = SubscriptionName.FromProjectSubscription(PubSubEmulatorFixture.Project, $"orders-sub-{Guid.NewGuid():N}");

        var publisher = await new PublisherServiceApiClientBuilder { Endpoint = emulator.Endpoint, ChannelCredentials = ChannelCredentials.Insecure }.BuildAsync();
        var subscriber = await new SubscriberServiceApiClientBuilder { Endpoint = emulator.Endpoint, ChannelCredentials = ChannelCredentials.Insecure }.BuildAsync();

        await publisher.CreateTopicAsync(topic);
        await subscriber.CreateSubscriptionAsync(subscription, topic, pushConfig: null, ackDeadlineSeconds: 60);

        var settings = StreamSource.Config<QueueTriggerConfig>(WorkflowTriggerKind.Queue,
            $$"""{"broker":"pubsub","projectId":"{{PubSubEmulatorFixture.Project}}","queue":"{{subscription.SubscriptionId}}","serviceUrl":"http://{{emulator.Endpoint}}"}""");

        await using var consumer = await PubSubConsumer.CreateAsync(settings, null, true, CancellationToken.None);

        await publisher.PublishAsync(topic, [new PubsubMessage { Data = ByteString.CopyFromUtf8("""{"id":1}"""), Attributes = { ["source"] = "test" } }]);

        var first = await StreamSource.ReceiveAsync(consumer, 1);

        first.Should().ContainSingle();
        StreamSource.Text(first[0]).Should().Be("""{"id":1}""");
        first[0].Headers["source"].Should().Be("test");

        await consumer.NackAsync(first[0], CancellationToken.None);

        var again = await StreamSource.ReceiveAsync(consumer, 1);

        again.Should().ContainSingle().Which.Id.Should().Be(first[0].Id);
        await consumer.AckAsync(again[0], CancellationToken.None);

        (await StreamSource.ReceiveAsync(consumer, 1, TimeSpan.FromSeconds(3))).Should().BeEmpty();
    }

    [Fact]
    public async Task ASubscriptionThatIsNotThere_ShouldBeNamedInTheError()
    {
        var settings = StreamSource.Config<QueueTriggerConfig>(WorkflowTriggerKind.Queue,
            $$"""{"broker":"pubsub","projectId":"{{PubSubEmulatorFixture.Project}}","queue":"missing-sub","serviceUrl":"http://{{emulator.Endpoint}}"}""");

        await using var consumer = await PubSubConsumer.CreateAsync(settings, null, true, CancellationToken.None);

        var receive = () => consumer.ReceiveAsync(1, TimeSpan.FromSeconds(2), CancellationToken.None);

        await receive.Should().ThrowAsync<EventTriggerException>().Where(e => e.Message.Contains("missing-sub"));
    }
}

#endregion

#region WebSocket

/// <summary>
/// A WebSocket server in the test: records what clients send, and sends what the test asks for.
/// </summary>
public sealed class TestWebSocketServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly ConcurrentQueue<WebSocket> _sockets = new();

    public ConcurrentQueue<string> Received { get; } = new();

    public ConcurrentQueue<(string Authorization, string App, string Subprotocol)> Connections { get; } = new();

    public string Url { get; private set; }

    private TestWebSocketServer()
    {
        var builder = WebApplication.CreateSlimBuilder();

        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.UseWebSockets();
        _app.Map("/ws", async (HttpContext context) =>
        {
            if (!context.WebSockets.IsWebSocketRequest)
            {
                context.Response.StatusCode = 400;
                return;
            }

            var protocol = context.WebSockets.WebSocketRequestedProtocols.FirstOrDefault();
            var socket = await context.WebSockets.AcceptWebSocketAsync(protocol);

            Connections.Enqueue((context.Request.Headers.Authorization.ToString(), context.Request.Headers["X-App"].ToString(), protocol));
            _sockets.Enqueue(socket);

            var buffer = new byte[4096];

            while (socket.State == WebSocketState.Open)
            {
                WebSocketReceiveResult result;

                try
                {
                    result = await socket.ReceiveAsync(buffer, CancellationToken.None);
                }
                catch (Exception)
                {
                    break;
                }

                if (result.MessageType == WebSocketMessageType.Close)
                    break;

                Received.Enqueue(Encoding.UTF8.GetString(buffer, 0, result.Count));
            }
        });
    }

    public static async Task<TestWebSocketServer> StartAsync()
    {
        var server = new TestWebSocketServer();

        await server._app.StartAsync();

        var address = server._app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

        server.Url = address.Replace("http://", "ws://") + "/ws";

        return server;
    }

    /// <summary>Sends a text message on the newest connection.</summary>
    public Task SendAsync(string text) => _sockets.Last().SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>Drops the newest connection.</summary>
    public Task DropAsync() => _sockets.Last().CloseOutputAsync(WebSocketCloseStatus.EndpointUnavailable, "going away", CancellationToken.None);

    public async Task WaitForAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + StreamSource.Wait;

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException("The condition was not met in time.");

            await Task.Delay(50);
        }
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}

[Trait("Trigger Sources", "WebSocket against a server in the test.")]
public class WebSocketSourceTests
{
    [Fact]
    public async Task Messages_ShouldArrive_AndTheConnectionShouldComeBackAfterADrop()
    {
        await using var server = await TestWebSocketServer.StartAsync();

        var settings = StreamSource.Config<WebSocketTriggerConfig>(WorkflowTriggerKind.WebSocket,
            $$"""{"url":"{{server.Url}}","headers":{"X-App":"milvaion"},"secretHeaders":{"Authorization":"ws-token"},"initialMessages":["{\"op\":\"subscribe\"}"],"subprotocol":"v1","reconnectMinSeconds":1,"reconnectMaxSeconds":2}""");
        var headers = new Dictionary<string, string> { ["X-App"] = "milvaion", ["Authorization"] = "Bearer abc" };

        await using var consumer = await WebSocketConsumer.CreateAsync(settings, headers, true, CancellationToken.None);

        await server.WaitForAsync(() => server.Received.Count == 1);
        server.Connections.Single().Should().Be(("Bearer abc", "milvaion", "v1"));
        server.Received.Single().Should().Be("""{"op":"subscribe"}""");

        await server.SendAsync("""{"price":10}""");
        await server.SendAsync("plain");

        var first = await StreamSource.ReceiveAsync(consumer, 2);

        first.Should().HaveCount(2);
        first[0].Event!["body"]!["price"]!.GetValue<int>().Should().Be(10);
        first[1].Event!["body"]!.GetValue<string>().Should().Be("plain");
        first[0].Event!["url"]!.GetValue<string>().Should().Be(server.Url);

        // The server goes away: the consumer says why, connects again and subscribes again.
        await server.DropAsync();
        await server.WaitForAsync(() => server.Connections.Count == 2 && server.Received.Count == 2);

        consumer.Connects.Should().Be(2);

        await server.SendAsync("""{"price":11}""");

        var after = await StreamSource.ReceiveAsync(consumer, 1);

        after.Single().Event!["body"]!["price"]!.GetValue<int>().Should().Be(11);
        consumer.Problem.Should().BeNull();
    }

    [Fact]
    public async Task AServerThatRefuses_ShouldFailAtOnce()
    {
        await using var server = await TestWebSocketServer.StartAsync();

        var settings = StreamSource.Config<WebSocketTriggerConfig>(WorkflowTriggerKind.WebSocket, $$"""{"url":"{{server.Url.Replace("/ws", "/nothing")}}"}""");

        var connect = () => WebSocketConsumer.CreateAsync(settings, new Dictionary<string, string>(), true, CancellationToken.None);

        await connect.Should().ThrowAsync<EventTriggerException>();
    }

    [Fact]
    public async Task APrivateAddress_ShouldBeRefused_WhenTheyAreNotAllowed()
    {
        var settings = StreamSource.Config<WebSocketTriggerConfig>(WorkflowTriggerKind.WebSocket, """{"url":"ws://127.0.0.1:9/ws"}""");

        var connect = () => WebSocketConsumer.CreateAsync(settings, new Dictionary<string, string>(), false, CancellationToken.None);

        await connect.Should().ThrowAsync<EventTriggerException>();
    }
}

#endregion

#region Azure Blob and Google Cloud Storage

public sealed class CloudStorageFixture : IAsyncLifetime
{
    private const string AccountKey = "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==";

    public IContainer Azurite { get; } = StreamSource.Container("mcr.microsoft.com/azure-storage/azurite:latest", 10000, "successfully listens",
        "azurite-blob", "--blobHost", "0.0.0.0", "--skipApiVersionCheck", "--loose");

    public IContainer FakeGcs { get; } = StreamSource.Container("fsouza/fake-gcs-server:latest", 4443, "server started", "-scheme", "http", "-port", "4443");

    public string AzureConnection => $"DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey={AccountKey};BlobEndpoint=http://{Azurite.Hostname}:{Azurite.GetMappedPublicPort(10000)}/devstoreaccount1;";

    public string GcsUrl => $"http://{FakeGcs.Hostname}:{FakeGcs.GetMappedPublicPort(4443)}";

    public Task InitializeAsync() => Task.WhenAll(Azurite.StartAsync(), FakeGcs.StartAsync());

    public async Task DisposeAsync()
    {
        await Azurite.DisposeAsync();
        await FakeGcs.DisposeAsync();
    }
}

[Trait("Trigger Sources", "Azure Blob on Azurite and Google Cloud Storage on fake-gcs-server.")]
public class CloudFileSourceTests(CloudStorageFixture storage) : IClassFixture<CloudStorageFixture>
{
    private static GlobPattern Glob(FileTriggerConfig config)
    {
        GlobPattern.TryCreate(config.Pattern, out var glob).Should().BeTrue();

        return glob;
    }

    [Fact]
    public async Task AzureBlob_ShouldListMatchingBlobsUnderThePrefix_AndMoveThemAfterwards()
    {
        var container = new BlobServiceClient(storage.AzureConnection).GetBlobContainerClient($"in{Guid.NewGuid():N}");

        await container.CreateAsync();
        await container.UploadBlobAsync("in/a.csv", BinaryData.FromString("a,b"));
        await container.UploadBlobAsync("in/b.txt", BinaryData.FromString("x"));
        await container.UploadBlobAsync("in/sub/c.csv", BinaryData.FromString("c"));
        await container.UploadBlobAsync("other/d.csv", BinaryData.FromString("d"));

        var config = StreamSource.Config<FileTriggerConfig>(WorkflowTriggerKind.File,
            $$"""{"protocol":"azureBlob","bucket":"{{container.Name}}","prefix":"in/","connectionSecret":"az","pattern":"*.csv","afterProcessing":"move","moveTo":"done/"}""");

        var source = await AzureBlobFileSource.OpenAsync(config, storage.AzureConnection, Glob(config), true, CancellationToken.None);
        var files = await source.ListAsync(CancellationToken.None);

        files.Select(f => f.Path).Should().Equal("in/a.csv");
        files[0].RelativePath.Should().Be("a.csv");
        files[0].Size.Should().Be(3);
        files[0].ETag.Should().NotBeNullOrEmpty();

        await source.AfterAsync(files[0], CancellationToken.None);

        (await container.GetBlobClient("in/a.csv").ExistsAsync()).Value.Should().BeFalse();
        (await container.GetBlobClient("done/a.csv").ExistsAsync()).Value.Should().BeTrue();
        (await source.ListAsync(CancellationToken.None)).Should().BeEmpty();
    }

    [Fact]
    public async Task AzureBlob_WithAWrongConnectionString_ShouldSaySo()
    {
        var config = StreamSource.Config<FileTriggerConfig>(WorkflowTriggerKind.File, """{"protocol":"azureBlob","bucket":"c","connectionSecret":"az"}""");

        var open = () => AzureBlobFileSource.OpenAsync(config, "not a connection string", Glob(config), true, CancellationToken.None);

        await open.Should().ThrowAsync<EventTriggerException>().Where(e => e.Message.Contains("connection string"));
    }

    [Fact]
    public async Task Gcs_ShouldListRecursively_AndMoveObjectsAfterwards()
    {
        var bucket = $"b{Guid.NewGuid():N}";

        using var http = new HttpClient { BaseAddress = new Uri(storage.GcsUrl) };

        (await http.PostAsync("/storage/v1/b?project=test", new StringContent($$"""{"name":"{{bucket}}"}""", Encoding.UTF8, "application/json"))).EnsureSuccessStatusCode();

        foreach (var (name, body) in new[] { ("in/a.json", "{}"), ("in/sub/b.json", "{\"b\":1}"), ("in/c.txt", "c") })
            (await http.PostAsync($"/upload/storage/v1/b/{bucket}/o?uploadType=media&name={Uri.EscapeDataString(name)}", new StringContent(body))).EnsureSuccessStatusCode();

        var config = StreamSource.Config<FileTriggerConfig>(WorkflowTriggerKind.File,
            $$"""{"protocol":"gcs","bucket":"{{bucket}}","prefix":"in/","serviceUrl":"{{storage.GcsUrl}}","pattern":"**/*.json","recursive":true,"afterProcessing":"move","moveTo":"done/"}""");

        var source = await GcsFileSource.OpenAsync(config, null, Glob(config), true, CancellationToken.None);
        var files = await source.ListAsync(CancellationToken.None);

        files.Select(f => f.RelativePath).Should().BeEquivalentTo(["a.json", "sub/b.json"]);

        foreach (var file in files)
            await source.AfterAsync(file, CancellationToken.None);

        (await source.ListAsync(CancellationToken.None)).Should().BeEmpty();

        var listing = JsonNode.Parse(await http.GetStringAsync($"/storage/v1/b/{bucket}/o?prefix=done/"))!;

        listing["items"]!.AsArray().Select(i => i!["name"]!.GetValue<string>()).Should().BeEquivalentTo(["done/a.json", "done/sub/b.json"]);

        await source.DisposeAsync();
    }
}

#endregion
