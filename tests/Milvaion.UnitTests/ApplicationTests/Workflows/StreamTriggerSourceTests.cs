using FluentAssertions;
using Milvaion.Application.Features.Workflows.WorkflowTriggers;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Application.GitSync;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Triggers.Sources;
using System.Text;
using System.Text.Json.Nodes;
using static Milvaion.UnitTests.ApplicationTests.GitSync.GitOpsFormatTests;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

/// <summary>
/// The trigger sources added with database changes, WebSockets, MQTT, NATS, Redis Streams, Pub/Sub, Azure Blob and Google
/// Cloud Storage: their settings, the helpers their consumers use, and how Git sync keeps triggers.
/// </summary>
public class StreamTriggerSourceTests
{
    private static EventTriggerConfig Parse(WorkflowTriggerKind kind, string json, out List<string> errors)
        => EventTriggerConfig.Parse(kind, JsonNode.Parse(json), out errors);

    #region Settings

    [Theory]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"mqtt","url":"mqtts://broker.example.com:8883","queue":"sensors/+/temp","qos":2,"username":"m","connectionSecret":"mqtt-pass"}""")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"mqtt","url":"mqtt://broker:1883","queue":"orders/#","qos":0}""")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"nats","url":"nats://n1:4222,nats://n2:4222","queue":"orders.>","groupId":"workers"}""")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"nats","url":"tls://nats.example.com:4222","queue":"orders.created","stream":"ORDERS","groupId":"milvaion","connectionSecret":"nats-token","mode":"batch","batchSize":50}""")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"redisStreams","connectionSecret":"redis","queue":"events","groupId":"g1"}""")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"pubsub","projectId":"my-project","queue":"orders-sub","connectionSecret":"gcp-key"}""")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"pubsub","projectId":"local","queue":"orders-sub","serviceUrl":"http://localhost:8085"}""")]
    [InlineData(WorkflowTriggerKind.Database, """{"connectionSecret":"orders-db","tables":["public.orders","items"]}""")]
    [InlineData(WorkflowTriggerKind.Database, """{"engine":"postgres","connectionSecret":"orders-db","tables":["orders"],"operations":["insert","truncate"],"publication":"orders_pub","slot":"orders_slot","mode":"batch","batchSize":100}""")]
    [InlineData(WorkflowTriggerKind.WebSocket, """{"url":"wss://stream.example.com/events","headers":{"X-App":"milvaion"},"secretHeaders":{"Authorization":"ws-token"},"initialMessages":["{\"op\":\"subscribe\"}"],"subprotocol":"v1","reconnectMinSeconds":2,"reconnectMaxSeconds":120}""")]
    [InlineData(WorkflowTriggerKind.File, """{"protocol":"azureBlob","bucket":"incoming","prefix":"in/","connectionSecret":"azure-storage","pattern":"*.csv","afterProcessing":"move","moveTo":"done/"}""")]
    [InlineData(WorkflowTriggerKind.File, """{"protocol":"gcs","bucket":"reports","connectionSecret":"gcp-key","recursive":true}""")]
    [InlineData(WorkflowTriggerKind.File, """{"protocol":"gcs","bucket":"reports","serviceUrl":"http://localhost:4443"}""")]
    public void Settings_ThatAreGood_ShouldBeAccepted(WorkflowTriggerKind kind, string json)
    {
        var config = Parse(kind, json, out var errors);

        errors.Should().BeEmpty();
        config.Should().BeOfType(EventTriggerConfig.TypeOf(kind));
    }

    [Theory]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"mqtt","url":"http://broker","queue":"a"}""", "url")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"mqtt","url":"mqtt://user:pw@broker","queue":"a"}""", "url")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"mqtt","url":"mqtt://broker","queue":"a/#/b"}""", "queue")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"mqtt","url":"mqtt://broker","queue":"a","qos":3}""", "qos")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"mqtt","url":"mqtt://broker","queue":"a","username":"u"}""", "connectionSecret")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"nats","queue":"a"}""", "url")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"nats","url":"nats://n","queue":"a b"}""", "queue")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"nats","url":"nats://n","queue":"a","stream":"bad name"}""", "stream")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"redisStreams","queue":"events"}""", "connectionSecret")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"pubsub","queue":"s","connectionSecret":"k"}""", "projectId")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"pubsub","projectId":"p","queue":"s"}""", "connectionSecret")]
    [InlineData(WorkflowTriggerKind.Database, """{"tables":["orders"]}""", "connectionSecret")]
    [InlineData(WorkflowTriggerKind.Database, """{"connectionSecret":"db","tables":[]}""", "tables")]
    [InlineData(WorkflowTriggerKind.Database, """{"connectionSecret":"db","tables":["bad name"]}""", "tables")]
    [InlineData(WorkflowTriggerKind.Database, """{"connectionSecret":"db","tables":["a.b.c"]}""", "tables")]
    [InlineData(WorkflowTriggerKind.Database, """{"connectionSecret":"db","tables":["orders"],"operations":["upsert"]}""", "operations")]
    [InlineData(WorkflowTriggerKind.Database, """{"connectionSecret":"db","tables":["orders"],"slot":"Has-Caps"}""", "slot")]
    [InlineData(WorkflowTriggerKind.Database, """{"connectionSecret":"db","tables":["orders"],"publication":"1pub"}""", "publication")]
    [InlineData(WorkflowTriggerKind.Database, """{"engine":"mysql","connectionSecret":"db","tables":["orders"]}""", "engine")]
    [InlineData(WorkflowTriggerKind.WebSocket, """{"url":"https://example.com"}""", "url")]
    [InlineData(WorkflowTriggerKind.WebSocket, """{"url":"wss://u:p@example.com"}""", "url")]
    [InlineData(WorkflowTriggerKind.WebSocket, """{"url":"wss://x","headers":{"Sec-WebSocket-Key":"k"}}""", "headers")]
    [InlineData(WorkflowTriggerKind.WebSocket, """{"url":"wss://x","headers":{"A":"1"},"secretHeaders":{"A":"s"}}""", "headers")]
    [InlineData(WorkflowTriggerKind.WebSocket, """{"url":"wss://x","reconnectMinSeconds":30,"reconnectMaxSeconds":10}""", "reconnectMaxSeconds")]
    [InlineData(WorkflowTriggerKind.File, """{"protocol":"azureBlob","bucket":"c"}""", "connectionSecret")]
    [InlineData(WorkflowTriggerKind.File, """{"protocol":"azureBlob","connectionSecret":"s"}""", "bucket")]
    [InlineData(WorkflowTriggerKind.File, """{"protocol":"gcs","bucket":"b"}""", "connectionSecret")]
    public void Settings_ThatAreWrong_ShouldBeRefused_NamingTheField(WorkflowTriggerKind kind, string json, string field)
    {
        Parse(kind, json, out var errors);

        errors.Should().Contain(e => e.StartsWith(field + ":"), because: string.Join(" | ", errors));
    }

    [Fact]
    public void Settings_ShouldDropTheFieldsOfOtherBrokers_AndDefaultTheirOwn()
    {
        var mqtt = (QueueTriggerConfig)Parse(WorkflowTriggerKind.Queue, """{"broker":"mqtt","url":"mqtt://b","queue":"a","region":"eu","projectId":"p","stream":"S"}""", out var errors);

        errors.Should().BeEmpty();
        mqtt.Region.Should().BeNull();
        mqtt.ProjectId.Should().BeNull();
        mqtt.Stream.Should().BeNull();
        mqtt.Qos.Should().Be(1);

        var rabbit = (QueueTriggerConfig)Parse(WorkflowTriggerKind.Queue, """{"broker":"rabbitmq","connectionSecret":"amqp","queue":"q","url":"mqtt://b","qos":2}""", out errors);

        errors.Should().BeEmpty();
        rabbit.Url.Should().BeNull();
        rabbit.Qos.Should().Be(1);
    }

    [Fact]
    public void Database_ShouldDefaultItsOperations_AndNameItsOwnSlotAndPublication()
    {
        var config = (DatabaseTriggerConfig)Parse(WorkflowTriggerKind.Database, """{"connectionSecret":"db","tables":["public.orders","items"]}""", out _);
        var id = Guid.Parse("0193a1b2-0000-7000-8000-00000000000a");

        config.EffectiveOperations.Should().BeEquivalentTo(["insert", "update", "delete"]);
        config.SlotFor(id).Should().Be($"milvaion_{id:N}");
        config.PublicationFor(id).Should().Be($"milvaion_{id:N}");
        DatabaseTriggerConfig.SplitTable("items").Should().Be(("public", "items"));
        DatabaseTriggerConfig.SplitTable("sales.orders").Should().Be(("sales", "orders"));
    }

    [Fact]
    public void Settings_ShouldNameTheSecretsTheyUse()
    {
        Parse(WorkflowTriggerKind.Database, """{"connectionSecret":"db","tables":["t"]}""", out _).SecretNames.Should().BeEquivalentTo(["db"]);
        Parse(WorkflowTriggerKind.WebSocket, """{"url":"wss://x","secretHeaders":{"Authorization":"tok"}}""", out _).SecretNames.Should().BeEquivalentTo(["tok"]);
        Parse(WorkflowTriggerKind.File, """{"protocol":"azureBlob","bucket":"c","connectionSecret":"az"}""", out _).SecretNames.Should().BeEquivalentTo(["az"]);
        Parse(WorkflowTriggerKind.Queue, """{"broker":"pubsub","projectId":"p","queue":"s","connectionSecret":"key"}""", out _).SecretNames.Should().BeEquivalentTo(["key"]);
    }

    [Fact]
    public void TriggerSettings_ShouldBeCheckedTheSameForEveryCaller()
    {
        var good = WorkflowTriggerSettings.Check(WorkflowTriggerKind.Database, JsonNode.Parse("""{"connectionSecret":"db","tables":["t"]}""").AsObject(), null, out var errors);

        errors.Should().BeEmpty();
        good.SecretNames.Should().BeEquivalentTo(["db"]);

        WorkflowTriggerSettings.Check(WorkflowTriggerKind.WebSocket, JsonNode.Parse("""{"url":"http://x"}""").AsObject(), null, out errors);

        errors.Should().NotBeEmpty();
    }

    #endregion

    #region Consumer helpers

    [Theory]
    [InlineData(16u, "t", "true")]
    [InlineData(16u, "f", "false")]
    [InlineData(23u, "42", "42")]
    [InlineData(20u, "-9007199254740993", "-9007199254740993")]
    [InlineData(1700u, "12.50", "12.50")]
    [InlineData(701u, "NaN", "\"NaN\"")]
    [InlineData(3802u, """{"a":[1,2]}""", """{"a":[1,2]}""")]
    [InlineData(114u, "not json", "\"not json\"")]
    [InlineData(25u, "plain text", "\"plain text\"")]
    [InlineData(1184u, "2026-12-16 10:00:00+00", "\"2026-12-16 10:00:00\\u002B00\"")]
    public void ColumnValues_ShouldBecomeJsonOfTheirType(uint typeId, string text, string json)
        => PostgresChangeConsumer.Convert(typeId, text).ToJsonString().Should().Be(json);

    [Fact]
    public void WalLevelMessage_ShouldSayWhatToChange()
    {
        var message = PostgresChangeConsumer.WalLevelMessage("replica");

        message.Should().Contain("'replica'").And.Contain("wal_level = logical").And.Contain("rds.logical_replication");
    }

    [Theory]
    [InlineData(1, 1, 60, 1)]
    [InlineData(2, 1, 60, 2)]
    [InlineData(4, 1, 60, 8)]
    [InlineData(10, 1, 60, 60)]
    [InlineData(1000, 5, 300, 300)]
    [InlineData(0, 3, 60, 3)]
    public void Reconnects_ShouldWaitLongerEachTime_UpToTheLongest(int failures, int min, int max, double seconds)
    {
        var wait = WebSocketConsumer.Backoff(failures, min, max).TotalSeconds;

        wait.Should().BeInRange(seconds * 0.8, seconds);
    }

    [Fact]
    public void RedisConnection_ShouldReadAddressesAndConnectionStrings()
    {
        var url = RedisStreamConsumer.ParseConnection("rediss://app:p%40ss@cache.example.com:6380/2");

        url.Ssl.Should().BeTrue();
        url.User.Should().Be("app");
        url.Password.Should().Be("p@ss");
        url.DefaultDatabase.Should().Be(2);
        url.EndPoints.Single().ToString().Should().Contain("cache.example.com").And.Contain("6380");

        var passwordOnly = RedisStreamConsumer.ParseConnection("redis://:secret@localhost");

        passwordOnly.Password.Should().Be("secret");
        passwordOnly.User.Should().BeNull();
        passwordOnly.EndPoints.Single().ToString().Should().Contain("6379");

        var plain = RedisStreamConsumer.ParseConnection("localhost:6379,password=x,ssl=true");

        plain.Password.Should().Be("x");
        plain.Ssl.Should().BeTrue();
    }

    [Fact]
    public async Task PushBuffer_ShouldHandBackGivenBackMessagesFirst()
    {
        var buffer = new PushBuffer(10);
        var a = new QueueMessage("a", Encoding.UTF8.GetBytes("a"), [], null);
        var b = new QueueMessage("b", Encoding.UTF8.GetBytes("b"), [], null);
        var c = new QueueMessage("c", Encoding.UTF8.GetBytes("c"), [], null);

        await buffer.WriteAsync(a, default);
        await buffer.WriteAsync(b, default);

        var first = await buffer.ReceiveAsync(1, TimeSpan.FromSeconds(1), default);

        first.Should().Equal(a);

        buffer.GiveBack(a);
        await buffer.WriteAsync(c, default);

        var rest = await buffer.ReceiveAsync(10, TimeSpan.FromMilliseconds(200), default);

        rest.Select(m => m.Id).Should().Equal("a", "b", "c");

        var none = await buffer.ReceiveAsync(10, TimeSpan.FromMilliseconds(50), default);

        none.Should().BeEmpty();
    }

    [Fact]
    public async Task PushBuffer_WhenCompletedWithAnError_ShouldThrowIt()
    {
        var buffer = new PushBuffer(10);

        buffer.Complete(new InvalidOperationException("gone"));

        var receive = () => buffer.ReceiveAsync(1, TimeSpan.FromMilliseconds(50), default);

        await receive.Should().ThrowAsync<InvalidOperationException>().WithMessage("gone");
    }

    #endregion

    #region Git sync

    private static WorkflowTrigger Trigger(Guid workflowId, WorkflowTriggerKind kind, string config, string secret = null) => new()
    {
        Id = Guid.NewGuid(),
        WorkflowId = workflowId,
        Name = "Orders",
        Kind = kind,
        Config = config,
        SecretName = secret,
        RateLimitPerMinute = 30,
        IsEnabled = true,
    };

    [Fact]
    public void Triggers_ShouldBeWrittenWithSecretReferences_AndReadBack()
    {
        var job = Job("Load");
        var workflow = Flow("Orders flow", job.Id);
        var trigger = Trigger(workflow.Id, WorkflowTriggerKind.WebSocket,
            """{"url":"wss://x","headers":{"X-App":"m"},"secretHeaders":{"Authorization":"ws_token"},"mode":"perMessage"}""");
        var hook = Trigger(workflow.Id, WorkflowTriggerKind.Webhook, null, secret: "hook_secret");
        hook.Name = "Hook";

        var snapshot = GitOpsFormat.FromProject([job], [workflow], [], [trigger, hook]);
        var files = GitOpsFormat.ToFiles(snapshot);
        var triggerFile = files.Single(f => f.Path.StartsWith(GitOpsFormat.TriggersFolder + "/") && f.Content.Contains("wss://x"));

        triggerFile.Content.Should().Contain("secret://ws_token").And.NotContain("\"ws_token\"");
        files.Single(f => f.Content.Contains("Hook")).Content.Should().Contain("secret://hook_secret");

        var read = GitOpsFormat.Read(files);

        read.Errors.Should().BeEmpty();
        read.Items.Values.Where(i => i.Kind == GitItemKind.Trigger).Should().HaveCount(2);
        read.Items[$"trigger:{trigger.Id}"].Hash.Should().Be(snapshot.Items[$"trigger:{trigger.Id}"].Hash);

        var spec = (GitTriggerSpec)read.Items[$"trigger:{trigger.Id}"].Spec;

        GitOpsFormat.ReferencesToSecrets(spec.Config)["secretHeaders"]!["Authorization"]!.GetValue<string>().Should().Be("ws_token");
        GitOpsFormat.ReferencesToSecrets(spec.Config)["headers"]!["X-App"]!.GetValue<string>().Should().Be("m");
    }

    [Theory]
    [InlineData("""{"kind":"trigger","workflowId":"0193a1b2-0000-7000-8000-000000000001","name":"x","triggerKind":"Database","config":{"connectionSecret":"Host=db;Password=hunter2","tables":["t"]}}""")]
    [InlineData("""{"kind":"trigger","workflowId":"0193a1b2-0000-7000-8000-000000000001","name":"x","triggerKind":"WebSocket","config":{"url":"wss://x","secretHeaders":{"Authorization":"Bearer abc"}}}""")]
    [InlineData("""{"kind":"trigger","workflowId":"0193a1b2-0000-7000-8000-000000000001","name":"x","secret":"plain-value"}""")]
    [InlineData("""{"kind":"trigger","name":"x"}""")]
    public void TriggerFiles_WithSecretValuesOrWithoutAWorkflow_ShouldBeRefused(string content)
    {
        var read = GitOpsFormat.Read([new GitOpsFile($"{GitOpsFormat.TriggersFolder}/x--0193a1b2-0000-7000-8000-0000000000ff.json", content)]);

        read.Items.Should().BeEmpty();
        read.Errors.Should().ContainSingle();
        read.Errors[0].Should().NotContain("hunter2").And.NotContain("Bearer abc");
    }

    [Fact]
    public void Plan_ShouldNotApplyATrigger_WhoseWorkflowIsNowhere()
    {
        var job = Job("Load");
        var workflow = Flow("Orders flow", job.Id);
        var orphan = Trigger(Guid.NewGuid(), WorkflowTriggerKind.Database, """{"connectionSecret":"db","tables":["t"]}""");
        var kept = Trigger(workflow.Id, WorkflowTriggerKind.Database, """{"connectionSecret":"db","tables":["t"]}""");

        var repository = GitOpsFormat.FromProject([job], [workflow], [], [orphan, kept]);
        var plan = GitOpsPlanner.Plan(repository, GitOpsFormat.FromProject([], [], []), null, GitConflictPolicy.Manual, false);

        plan.Items.Single(i => i.Key == $"trigger:{orphan.Id}").Selected.Should().BeFalse();
        plan.Items.Single(i => i.Key == $"trigger:{kept.Id}").Selected.Should().BeTrue();

        // Triggers come after the workflows they start.
        plan.Items.FindIndex(i => i.Key == $"trigger:{kept.Id}").Should().BeGreaterThan(plan.Items.FindIndex(i => i.Key == $"workflow:{workflow.Id}"));
    }

    #endregion
}
