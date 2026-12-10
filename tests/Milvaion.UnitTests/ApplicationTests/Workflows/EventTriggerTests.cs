using FluentAssertions;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Triggers;
using Milvaion.Infrastructure.Services.Triggers.Sources;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

/// <summary>
/// Event triggers: their settings, conditions and inputs, the keys that make an event start one run, file patterns and
/// the guard against flow triggers that start each other.
/// </summary>
public class EventTriggerTests
{
    private static readonly DateTimeOffset _now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    private static EventTriggerConfig Parse(WorkflowTriggerKind kind, string json, out List<string> errors)
        => EventTriggerConfig.Parse(kind, JsonNode.Parse(json), out errors);

    #region Settings

    [Theory]
    [InlineData(WorkflowTriggerKind.Flow, """{"sourceType":"workflow","sourceId":"0193a1b2-0000-7000-8000-000000000001","states":["success","partial"]}""")]
    [InlineData(WorkflowTriggerKind.Flow, """{"sourceType":"job","sourceId":"0193a1b2-0000-7000-8000-000000000001","states":["failure","timeout"],"condition":"{{ input.result.count > 0 }}"}""")]
    [InlineData(WorkflowTriggerKind.Polling, """{"intervalSeconds":30,"source":"http","http":{"url":"https://example.com/status","method":"GET","headers":{"Accept":"application/json"}},"condition":"{{ input.response.status == 200 }}","dedupeKey":"{{ input.response.body.version }}"}""")]
    [InlineData(WorkflowTriggerKind.Polling, """{"source":"job","jobId":"0193a1b2-0000-7000-8000-000000000002","intervalSeconds":300}""")]
    [InlineData(WorkflowTriggerKind.Email, """{"host":"imap.example.com","username":"ops","passwordSecret":"imap-pass","folder":"INBOX","subjectContains":"invoice","afterProcessing":"move","moveToFolder":"Done"}""")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"rabbitmq","connectionSecret":"amqp","queue":"orders","mode":"perMessage","maxConcurrentRuns":3}""")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"kafka","bootstrapServers":"kafka-1:9092,kafka-2:9092","queue":"events","mode":"batch","batchSize":50}""")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"sqs","queue":"https://sqs.eu-west-1.amazonaws.com/123456789012/jobs","username":"AKIAEXAMPLE","connectionSecret":"aws-secret","region":"eu-west-1","batchSize":10}""")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"serviceBus","connectionSecret":"sb","queue":"topic-a","subscription":"milvaion"}""")]
    [InlineData(WorkflowTriggerKind.File, """{"protocol":"sftp","host":"files.example.com","username":"drop","passwordSecret":"sftp-pass","path":"/incoming","pattern":"*.csv","afterProcessing":"move","moveTo":"/done"}""")]
    [InlineData(WorkflowTriggerKind.File, """{"protocol":"s3","bucket":"reports","prefix":"in/","region":"eu-central-1","accessKeyId":"AKIAEXAMPLE","secretKeySecret":"s3-secret","pattern":"**/*.json","recursive":true}""")]
    public void Settings_ThatAreGood_ShouldBeAccepted(WorkflowTriggerKind kind, string json)
    {
        var config = Parse(kind, json, out var errors);

        errors.Should().BeEmpty();
        config.Should().BeOfType(EventTriggerConfig.TypeOf(kind));
    }

    [Theory]
    [InlineData(WorkflowTriggerKind.Flow, """{"sourceType":"job","sourceId":"0193a1b2-0000-7000-8000-000000000001","states":["partial"]}""")]
    [InlineData(WorkflowTriggerKind.Flow, """{"sourceType":"queue","sourceId":"0193a1b2-0000-7000-8000-000000000001"}""")]
    [InlineData(WorkflowTriggerKind.Flow, """{"sourceType":"workflow","sourceId":"0193a1b2-0000-7000-8000-000000000001","unknown":1}""")]
    [InlineData(WorkflowTriggerKind.Polling, """{"intervalSeconds":1,"source":"http","http":{"url":"https://example.com"}}""")]
    [InlineData(WorkflowTriggerKind.Polling, """{"source":"http","http":{"url":"ftp://example.com"}}""")]
    [InlineData(WorkflowTriggerKind.Polling, """{"source":"http","http":{"url":"https://user:pass@example.com"}}""")]
    [InlineData(WorkflowTriggerKind.Polling, """{"source":"job"}""")]
    [InlineData(WorkflowTriggerKind.Polling, """{"source":"http","http":{"url":"https://example.com"},"condition":"input.ok"}""")]
    [InlineData(WorkflowTriggerKind.Email, """{"host":"imap.example.com","username":"ops","passwordSecret":"p","afterProcessing":"none","unseenOnly":true}""")]
    [InlineData(WorkflowTriggerKind.Email, """{"host":"imap.example.com","username":"ops","passwordSecret":"p","afterProcessing":"move"}""")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"mqtt","queue":"a"}""")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"rabbitmq","queue":"orders"}""")]
    [InlineData(WorkflowTriggerKind.Queue, """{"broker":"sqs","queue":"https://sqs.eu-west-1.amazonaws.com/1/jobs","username":"a","connectionSecret":"s","region":"eu-west-1","batchSize":50}""")]
    [InlineData(WorkflowTriggerKind.File, """{"protocol":"sftp","host":"files.example.com","username":"drop","path":"/incoming"}""")]
    [InlineData(WorkflowTriggerKind.File, """{"protocol":"sftp","host":"files.example.com","username":"drop","passwordSecret":"p","path":"incoming"}""")]
    [InlineData(WorkflowTriggerKind.File, """{"protocol":"s3","bucket":"reports","region":"eu-central-1","accessKeyId":"a","secretKeySecret":"s","afterProcessing":"move"}""")]
    [InlineData(WorkflowTriggerKind.Webhook, """{}""")]
    public void Settings_ThatAreWrong_ShouldBeRefused(WorkflowTriggerKind kind, string json)
    {
        Parse(kind, json, out var errors);

        errors.Should().NotBeEmpty();
    }

    [Fact]
    public void Settings_ShouldNameTheSecretsTheyUse()
    {
        var config = Parse(WorkflowTriggerKind.Polling, """{"source":"http","http":{"url":"https://example.com","secretHeaders":{"Authorization":"api-token"}}}""", out var errors);

        errors.Should().BeEmpty();
        config.SecretNames.Should().Equal("api-token");
    }

    [Fact]
    public void Settings_ShouldRoundTripThroughTheirStoredForm()
    {
        var config = Parse(WorkflowTriggerKind.Queue, """{"broker":"rabbitmq","connectionSecret":"amqp","queue":"orders","maxConcurrentRuns":3}""", out _);

        var read = EventTriggerConfig.Read<QueueTriggerConfig>(config.ToJson());

        read.Queue.Should().Be("orders");
        read.MaxConcurrentRuns.Should().Be(3);
        read.Mode.Should().Be("perMessage");
    }

    #endregion

    #region Conditions and input

    [Theory]
    [InlineData(null, true)]
    [InlineData("{{ input.response.status == 200 }}", true)]
    [InlineData("{{ input.response.status == 500 }}", false)]
    [InlineData("{{ input.response.body.items[?(item.ready)].id }}", null)]
    [InlineData("{{ input.missing }}", false)]
    public void Condition_ShouldBeEvaluatedOnTheEvent(string condition, bool? expected)
    {
        var @event = JsonNode.Parse("""{"response":{"status":200,"body":{"items":[{"id":1,"ready":true}]}}}""");

        var evaluate = () => EventTriggerExpressions.IsTrue(condition, @event, _now);

        if (expected == null)
            evaluate.Should().Throw<FormatException>();
        else
            evaluate().Should().Be(expected.Value);
    }

    [Fact]
    public void Input_WithoutATemplate_ShouldBeTheEvent()
    {
        var @event = JsonNode.Parse("""{"subject":"Invoice 7"}""");

        EventTriggerExpressions.BuildInput(null, @event, _now)!.ToJsonString().Should().Be("""{"subject":"Invoice 7"}""");
    }

    [Fact]
    public void Input_FromATemplate_ShouldTakeValuesOfTheEvent()
    {
        var template = JsonNode.Parse("""{"title":"{{ input.subject }}","count":"{{ input.size }}","fixed":"x"}""")!.AsObject();
        var @event = JsonNode.Parse("""{"subject":"Invoice 7","size":3}""");

        EventTriggerExpressions.BuildInput(template, @event, _now)!.ToJsonString().Should().Be("""{"title":"Invoice 7","count":3,"fixed":"x"}""");
    }

    [Fact]
    public void Condition_ThatRefersToSteps_ShouldBeRefused()
    {
        var errors = new List<string>();

        EventTriggerExpressions.ValidateCondition("{{ steps.a.result }}", "condition", errors);

        errors.Should().NotBeEmpty();
    }

    #endregion

    #region Dedupe

    [Fact]
    public void Key_ThatIsShort_ShouldBeKept_AndALongOneHashed()
    {
        EventTriggerExpressions.Key("mail", "<a@b>").Should().Be("mail:<a@b>");

        var longKey = EventTriggerExpressions.Key("file", new string('x', 500));

        longKey.Should().StartWith("file#").And.HaveLength("file#".Length + 64);
        EventTriggerExpressions.Key("file", new string('x', 500)).Should().Be(longKey);
    }

    [Fact]
    public void FileKey_ShouldChange_WhenTheFileIsWrittenAgain()
    {
        var first = new FoundFile("/in/a.csv", "a.csv", 10, new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), null);

        first.Key.Should().Be((first with { }).Key);
        (first with { Size = 11 }).Key.Should().NotBe(first.Key);
        (first with { ModifiedAt = first.ModifiedAt!.Value.AddSeconds(1) }).Key.Should().NotBe(first.Key);
        (first with { ETag = "abc" }).Key.Should().NotBe(first.Key);
    }

    [Fact]
    public void PollingValue_ShouldFireOnlyWhenItChanges()
    {
        var config = new PollingTriggerConfig { DedupeKey = "{{ input.response.body.version }}" };
        var @event = JsonNode.Parse("""{"response":{"body":{"version":"1.2"}}}""");

        var (isNew, watermark) = EventTriggerChecker.NewValue(config, @event, null, _now);

        isNew.Should().BeTrue();
        watermark.Should().Be("\"1.2\"");

        EventTriggerChecker.NewValue(config, @event, watermark, _now).IsNew.Should().BeFalse();
        EventTriggerChecker.NewValue(config, JsonNode.Parse("""{"response":{"body":{"version":"1.3"}}}"""), watermark, _now).IsNew.Should().BeTrue();
    }

    [Fact]
    public void PollingWithoutAKey_ShouldFireEveryTime()
        => EventTriggerChecker.NewValue(new PollingTriggerConfig(), JsonNode.Parse("{}"), "anything", _now).IsNew.Should().BeTrue();

    [Fact]
    public void MailWatermark_ShouldRoundTrip_AndReadNothingFromGarbage()
    {
        ImapMailSource.ParseWatermark(ImapMailSource.FormatWatermark(42, 1001)).Should().Be((42u, 1001u));
        ImapMailSource.ParseWatermark(null).Should().Be((0u, 0u));
        ImapMailSource.ParseWatermark("x:y").Should().Be((0u, 0u));
    }

    [Fact]
    public void BatchKey_ShouldNotDependOnOrder_AndNeedIds()
    {
        var a = new QueueMessage("1", [], [], null);
        var b = new QueueMessage("2", [], [], null);

        QueueTriggerRunner.BatchKey([a, b]).Should().Be(QueueTriggerRunner.BatchKey([b, a]));
        QueueTriggerRunner.BatchKey([a, new QueueMessage(null, [], [], null)]).Should().BeNull();
        new QueueMessage(null, [], [], null).Key.Should().BeNull();
    }

    [Fact]
    public void QueueEvent_ShouldParseJsonBodies_AndKeepTextOnes()
    {
        var config = new QueueTriggerConfig { Broker = "rabbitmq", Queue = "orders", BodyFormat = "json" };

        var json = QueueConsumerFactory.ToEvent(new QueueMessage("1", "{\"id\":5}"u8.ToArray(), new() { ["k"] = "v" }, null), config, _now.UtcDateTime);
        var text = QueueConsumerFactory.ToEvent(new QueueMessage("2", "not json"u8.ToArray(), [], null), config, _now.UtcDateTime);

        json["body"]!["id"]!.GetValue<int>().Should().Be(5);
        json["headers"]!["k"]!.GetValue<string>().Should().Be("v");
        text["body"]!.GetValue<string>().Should().Be("not json");
    }

    #endregion

    #region File patterns

    [Theory]
    [InlineData("*.csv", "a.csv", true)]
    [InlineData("*.csv", "dir/a.csv", false)]
    [InlineData("**/*.csv", "dir/a.csv", true)]
    [InlineData("**/*.csv", "a.csv", true)]
    [InlineData("report-??.txt", "report-01.txt", true)]
    [InlineData("report-??.txt", "report-1.txt", false)]
    [InlineData("[ab]*.log", "b1.log", true)]
    [InlineData("[!ab]*.log", "b1.log", false)]
    [InlineData("*.{csv,json}", "x.json", true)]
    [InlineData("*.{csv,json}", "x.xml", false)]
    [InlineData("*", "anything.bin", true)]
    public void Glob_ShouldMatchPaths(string pattern, string path, bool expected)
    {
        GlobPattern.TryCreate(pattern, out var glob).Should().BeTrue();

        glob.IsMatch(path).Should().Be(expected);
    }

    #endregion

    #region Flow triggers

    private static readonly Guid _source = Guid.CreateVersion7();
    private static readonly Guid _target = Guid.CreateVersion7();

    private static FlowEnd End(string type = "workflow", Guid? sourceId = null, string state = "success", int depth = 0)
        => new(type, sourceId ?? _source, "source", Guid.CreateVersion7(), "Completed", state, null, null, null, null, null, depth, 1);

    [Theory]
    [InlineData(JobOccurrenceStatus.Completed, "success")]
    [InlineData(JobOccurrenceStatus.Failed, "failure")]
    [InlineData(JobOccurrenceStatus.Unknown, "failure")]
    [InlineData(JobOccurrenceStatus.TimedOut, "timeout")]
    [InlineData(JobOccurrenceStatus.Cancelled, "cancelled")]
    [InlineData(JobOccurrenceStatus.Running, null)]
    [InlineData(JobOccurrenceStatus.Queued, null)]
    public void JobStatus_ShouldMapToAState(JobOccurrenceStatus status, string state) => FlowTriggerEvents.StateOf(status).Should().Be(state);

    [Theory]
    [InlineData(WorkflowStatus.Completed, null, "success")]
    [InlineData(WorkflowStatus.PartiallyCompleted, null, "partial")]
    [InlineData(WorkflowStatus.Failed, "boom", "failure")]
    [InlineData(WorkflowStatus.Cancelled, "by user", "cancelled")]
    [InlineData(WorkflowStatus.Cancelled, FlowTriggerEvents.RunTimeoutError, "timeout")]
    [InlineData(WorkflowStatus.Running, null, null)]
    public void WorkflowStatus_ShouldMapToAState(WorkflowStatus status, string error, string state) => FlowTriggerEvents.StateOf(status, error).Should().Be(state);

    [Fact]
    public void Flow_ShouldMatchOnlyItsSourceAndStates()
    {
        var config = new FlowTriggerConfig { SourceType = "workflow", SourceId = _source, States = ["failure", "timeout"] };

        FlowTriggerEvents.Matches(config, End(state: "failure")).Should().BeTrue();
        FlowTriggerEvents.Matches(config, End(state: "success")).Should().BeFalse();
        FlowTriggerEvents.Matches(config, End(sourceId: Guid.CreateVersion7(), state: "failure")).Should().BeFalse();
        FlowTriggerEvents.Matches(config, End(type: "job", state: "failure")).Should().BeFalse();
    }

    [Fact]
    public void Flow_WithoutStates_ShouldMatchAnyEnd()
        => FlowTriggerEvents.Matches(new FlowTriggerConfig { SourceType = "workflow", SourceId = _source }, End(state: "cancelled")).Should().BeTrue();

    [Fact]
    public void Flow_ShouldNotStartAWorkflowFromItsOwnEnd()
        => FlowTriggerEvents.Refusal(End(sourceId: _target), _target, FlowTriggerEvents.DefaultMaxDepth).Should().NotBeNull();

    [Fact]
    public void Flow_ShouldStopAChainAtTheMaximumDepth()
    {
        FlowTriggerEvents.Refusal(End(depth: 4), _target, 5).Should().BeNull();
        FlowTriggerEvents.Refusal(End(depth: 5), _target, 5).Should().NotBeNull();
    }

    [Fact]
    public void Flow_ShouldKeyEachEndOnce()
    {
        var end = End(state: "failure");

        FlowTriggerEvents.KeyOf(end).Should().Be(FlowTriggerEvents.KeyOf(end with { Depth = 3 }));
        FlowTriggerEvents.KeyOf(end).Should().NotBe(FlowTriggerEvents.KeyOf(end with { State = "success" }));
        FlowTriggerEvents.KeyOf(end).Should().NotBe(FlowTriggerEvents.KeyOf(End(state: "failure")));
    }

    [Fact]
    public void FlowEvent_ShouldCarryTheResultOfTheUpstream()
    {
        var end = End() with { Result = FlowTriggerEvents.ParseResult("""{"rows":3}"""), Error = null };

        var @event = FlowTriggerEvents.ToEvent(end);

        @event["state"]!.GetValue<string>().Should().Be("success");
        @event["result"]!["rows"]!.GetValue<int>().Should().Be(3);
        @event["source"]!["type"]!.GetValue<string>().Should().Be("workflow");
        FlowTriggerEvents.ParseResult("plain text")!.GetValue<string>().Should().Be("plain text");
        FlowTriggerEvents.ParseResult(null).Should().BeNull();
    }

    #endregion
}
