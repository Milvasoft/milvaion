using FluentAssertions;
using Fulow.Api.Services.Apps;
using Fulow.Application.Features.Apps;
using System.Text.Json.Nodes;

namespace Fulow.UnitTests.ApplicationTests;

/// <summary>
/// The page of an app: its components and their checks, its access settings, the data path and the run limit.
/// </summary>
[Trait("Application Unit Tests", "App builder unit tests.")]
public class AppDefinitionTests
{
    private static readonly Guid _workflow = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static string Page(string components) => $$"""{ "components": [ {{components}} ] }""";

    private static AppDefinition Parse(string json, out List<string> errors) => AppDefinition.Parse(JsonNode.Parse(json), out errors);

    [Fact]
    public void Page_ShouldBeReadAndCleaned()
    {
        var json = Page($$"""
            { "id": " heading ", "type": "TEXT", "text": " Refunds ", "variant": "Heading", "width": 12, "workflowId": "{{_workflow}}" },
            { "id": "refund", "type": "form", "workflowId": "{{_workflow}}", "label": " Send ", "waitForResult": true, "timeoutSeconds": 20, "width": 6, "columns": ["x"] },
            { "id": "result", "type": "table", "source": { "kind": "component", "componentId": "refund", "workflowId": "{{_workflow}}" }, "columns": ["id", " amount ", "id"], "width": 6 },
            { "id": "count", "type": "kv", "namespace": "shop", "key": "refunds.count", "width": 3 },
            { "id": "recent", "type": "runs", "workflowId": "{{_workflow}}", "limit": 5, "width": 9, "waitForResult": false }
            """);

        var page = Parse(json, out var errors);

        errors.Should().BeEmpty();
        page.Components.Should().HaveCount(5);

        var heading = page.Find("heading");
        heading.Type.Should().Be(AppComponentTypes.Text);
        heading.Text.Should().Be("Refunds");
        heading.Variant.Should().Be("heading");
        heading.WorkflowId.Should().BeNull("a text runs nothing");

        var form = page.Find("refund");
        form.Label.Should().Be("Send");
        form.Timeout.Should().Be(20);
        form.Columns.Should().BeNull("columns belong to tables");

        page.Find("result").Columns.Should().Equal("id", "amount");
        page.Find("result").Source.WorkflowId.Should().BeNull("a component source names a component");
        page.Find("recent").WaitForResult.Should().BeNull();
        page.WorkflowIds().Should().Equal(_workflow);
    }

    [Theory]
    [InlineData("""{ "id": "1bad", "type": "text", "text": "x" }""", "The id")]
    [InlineData("""{ "id": "a", "type": "slider" }""", "The type")]
    [InlineData("""{ "id": "a", "type": "text", "text": "x", "width": 13 }""", "The width")]
    [InlineData("""{ "id": "a", "type": "text" }""", "Write the text")]
    [InlineData("""{ "id": "a", "type": "form" }""", "Choose the workflow")]
    [InlineData("""{ "id": "a", "type": "table" }""", "Choose where its data comes from")]
    [InlineData("""{ "id": "a", "type": "table", "source": { "kind": "web" } }""", "lastRun, component, kv or tool")]
    [InlineData("""{ "id": "a", "type": "chart", "source": { "kind": "kv", "key": "k" }, "xField": "day" }""", "1 to 8 keys of values")]
    [InlineData("""{ "id": "a", "type": "kv", "namespace": "Bad Space", "key": "k" }""", "The namespace")]
    [InlineData("""{ "id": "a", "type": "kv", "key": "k", "path": "a..b" }""", "The path")]
    [InlineData("""{ "id": "a", "type": "text", "text": "x" }, { "id": "a", "type": "text", "text": "y" }""", "Two components")]
    [InlineData("""{ "id": "t", "type": "table", "source": { "kind": "component", "componentId": "t" } }""", "a form, a button or a code component")]
    [InlineData("""{ "id": "c", "type": "code" }""", "Write the code")]
    [InlineData("""{ "id": "c", "type": "code", "code": "<p>x</p>", "height": 31 }""", "The height")]
    [InlineData("""{ "id": "c", "type": "text", "text": "x", "height": 0 }""", "The height")]
    [InlineData("""{ "id": "c", "type": "code", "code": "<p>x</p>" }, { "id": "t", "type": "table", "source": { "kind": "component", "componentId": "c" } }""", "a form, a button or a code component")]
    public void Page_ShouldBeRefused(string components, string error)
    {
        var page = Parse(Page(components), out var errors);

        page.Should().BeNull();
        errors.Should().Contain(e => e.Contains(error));
    }

    [Fact]
    public void CodeComponent_ShouldKeepItsCodeWorkflowAndSource()
    {
        var json = Page($$"""
            { "id": "board", "type": "code", "code": "<div id='x'></div><script>fulow.onData(d => {})</script>", "workflowId": "{{_workflow}}", "waitForResult": true, "timeoutSeconds": 15, "source": { "kind": "kv", "key": "stats" }, "path": "today", "height": 8, "label": "x", "columns": ["a"] },
            { "id": "plain", "type": "code", "code": "<p>Hi</p>", "waitForResult": true, "workflowId": "00000000-0000-0000-0000-000000000000" },
            { "id": "rows", "type": "table", "source": { "kind": "component", "componentId": "board" } },
            { "id": "note", "type": "text", "text": "x", "code": "<p>no</p>", "height": 4 }
            """);

        var page = Parse(json, out var errors);

        errors.Should().BeEmpty();

        var board = page.Find("board");
        board.Code.Should().Contain("fulow.onData");
        board.WorkflowId.Should().Be(_workflow);
        board.StartsRuns.Should().BeTrue();
        board.Timeout.Should().Be(15);
        board.Source.Key.Should().Be("stats");
        board.Path.Should().Be("today");
        board.Height.Should().Be(8);
        board.Label.Should().BeNull("code has no button of its own");
        board.Columns.Should().BeNull();

        var plain = page.Find("plain");
        plain.WorkflowId.Should().BeNull("an empty workflow means none");
        plain.StartsRuns.Should().BeFalse();
        plain.WaitForResult.Should().BeNull("there is no run to wait for");
        plain.Source.Should().BeNull();

        page.Find("note").Code.Should().BeNull("code belongs to code components");
        page.Find("note").Height.Should().Be(4, "every component may set its height");
    }

    [Fact]
    public void CodeComponent_Actions_ShouldNameTheWorkflowsItStarts()
    {
        var other = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var json = Page($$"""
            { "id": "site", "type": "code", "code": "<p>x</p>", "workflowId": "{{_workflow}}", "path": "items", "waitForResult": true, "timeoutSeconds": 10,
              "actions": [ { "name": " save ", "workflowId": "{{other}}" }, { "name": "notify", "workflowId": "{{other}}", "waitForResult": false, "timeoutSeconds": 5 } ] },
            { "id": "form1", "type": "form", "workflowId": "{{_workflow}}", "path": "rows", "actions": [ { "name": "x", "workflowId": "{{other}}" } ] },
            { "id": "only", "type": "code", "code": "<p>x</p>", "actions": [ { "name": "go", "workflowId": "{{other}}" } ] }
            """);

        var page = Parse(json, out var errors);

        errors.Should().BeEmpty();
        page.WorkflowIds().Should().BeEquivalentTo([_workflow, other]);

        var site = page.Find("site");
        site.Actions.Select(a => a.Name).Should().Equal("save", "notify");
        site.RunTarget(null).Should().Be(new AppRunTarget(_workflow, true, 10, null), "code gets the whole result");
        site.RunTarget("save").Should().Be(new AppRunTarget(other, true, AppDefinition.DefaultTimeoutSeconds, null));
        site.RunTarget("notify").Should().Be(new AppRunTarget(other, false, 5, null));
        site.RunTarget("missing").Should().BeNull();

        page.Find("form1").Actions.Should().BeNull("actions belong to code");
        page.Find("form1").RunTarget(null).ResultPath.Should().Be("rows");
        page.Find("form1").RunTarget("x").Should().BeNull();

        page.Find("only").StartsRuns.Should().BeTrue();
        page.Find("only").RunTarget(null).Should().BeNull();
    }

    [Fact]
    public void Placement_ShouldBeKept()
    {
        var page = Parse(Page("""{ "id": "a", "type": "text", "text": "x", "x": 6, "y": 4, "width": 6, "height": 3, "autoHeight": true }, { "id": "b", "type": "text", "text": "x", "autoHeight": false }"""), out var errors);

        errors.Should().BeEmpty();
        page.Find("a").X.Should().Be(6);
        page.Find("a").Y.Should().Be(4);
        page.Find("a").AutoHeight.Should().BeTrue();
        page.Find("b").AutoHeight.Should().BeNull("false is the default");
    }

    [Theory]
    [InlineData("""{ "id": "a", "type": "text", "text": "x", "x": 8, "y": 0, "width": 6 }""", "fit in 12 columns")]
    [InlineData("""{ "id": "a", "type": "text", "text": "x", "x": -1, "y": 0 }""", "fit in 12 columns")]
    [InlineData("""{ "id": "a", "type": "text", "text": "x", "x": 0, "y": -2 }""", "The row is")]
    [InlineData("""{ "id": "a", "type": "text", "text": "x", "x": 0 }""", "or neither")]
    public void Placement_OutOfTheGrid_ShouldBeRefused(string component, string error)
    {
        Parse(Page(component), out var errors).Should().BeNull();
        errors.Should().Contain(e => e.Contains(error));
    }

    [Fact]
    public void Components_ShouldStartAJobInsteadOfAWorkflow()
    {
        var job = Guid.Parse("33333333-3333-3333-3333-333333333333");
        var json = Page($$"""
            { "id": "send", "type": "form", "jobId": "{{job}}", "workflowId": "00000000-0000-0000-0000-000000000000", "waitForResult": true, "path": "count" },
            { "id": "go", "type": "button", "jobId": "{{job}}", "input": { "dryRun": true } },
            { "id": "recent", "type": "runs", "jobId": "{{job}}", "limit": 3 },
            { "id": "last", "type": "table", "source": { "kind": "lastRun", "jobId": "{{job}}" } },
            { "id": "site", "type": "code", "code": "<p>x</p>", "jobId": "{{job}}", "actions": [ { "name": "flow", "workflowId": "{{_workflow}}" }, { "name": "clean", "jobId": "{{job}}", "waitForResult": false } ] },
            { "id": "note", "type": "text", "text": "x", "jobId": "{{job}}" }
            """);

        var page = Parse(json, out var errors);

        errors.Should().BeEmpty();
        page.JobIds().Should().Equal(job);
        page.WorkflowIds().Should().Equal(_workflow);
        page.Find("send").WorkflowId.Should().BeNull("an empty workflow means none");
        page.Find("send").RunTarget(null).Should().Be(new AppRunTarget(null, true, AppDefinition.DefaultTimeoutSeconds, "count", job));
        page.Find("go").StartsRuns.Should().BeTrue();
        page.Find("site").RunTarget(null).JobId.Should().Be(job);
        page.Find("site").RunTarget("flow").Should().Be(new AppRunTarget(_workflow, true, AppDefinition.DefaultTimeoutSeconds, null));
        page.Find("site").RunTarget("clean").Should().Be(new AppRunTarget(null, false, AppDefinition.DefaultTimeoutSeconds, null, job));
        page.Find("note").JobId.Should().BeNull("a text runs nothing");
    }

    [Theory]
    [InlineData("""{ "id": "a", "type": "button", "workflowId": "11111111-1111-1111-1111-111111111111", "jobId": "33333333-3333-3333-3333-333333333333" }""", "one of them")]
    [InlineData("""{ "id": "a", "type": "code", "code": "x", "workflowId": "11111111-1111-1111-1111-111111111111", "jobId": "33333333-3333-3333-3333-333333333333" }""", "not both")]
    [InlineData("""{ "id": "a", "type": "chart", "xField": "x", "yFields": ["y"], "source": { "kind": "lastRun" } }""", "the workflow or the job whose latest run")]
    public void Components_WithBothOrNeitherTarget_ShouldBeRefused(string component, string error)
    {
        Parse(Page(component), out var errors).Should().BeNull();
        errors.Should().Contain(e => e.Contains(error));
    }

    [Fact]
    public void JobFormSchema_ShouldShowTypableKeysWithoutTheSavedText()
    {
        var schema = AppRuntimeService.JobFormSchema("""{ "customer": "secret-key", "count": 3, "rate": 1.5, "dryRun": true, "tags": ["a"], "options": { "x": 1 } }""");
        var properties = schema["properties"].AsObject();

        properties.Select(p => p.Key).Should().Equal("customer", "count", "rate", "dryRun");
        properties["customer"]["type"].GetValue<string>().Should().Be("string");
        properties["customer"]["default"].Should().BeNull("saved text may be a secret");
        properties["count"]["type"].GetValue<string>().Should().Be("integer");
        properties["count"]["default"].GetValue<int>().Should().Be(3);
        properties["rate"]["type"].GetValue<string>().Should().Be("number");
        properties["dryRun"]["default"].GetValue<bool>().Should().BeTrue();

        AppRuntimeService.JobFormSchema("not json")["properties"].AsObject().Should().BeEmpty();
        AppRuntimeService.JobFormSchema(null)["properties"].AsObject().Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{ "name": "1bad", "workflowId": "11111111-1111-1111-1111-111111111111" }""", "An action name")]
    [InlineData("""{ "name": "a" }""", "Choose the workflow or the job of the action a")]
    [InlineData("""{ "name": "a", "workflowId": "11111111-1111-1111-1111-111111111111", "jobId": "33333333-3333-3333-3333-333333333333" }""", "one of them")]
    [InlineData("""{ "name": "a", "workflowId": "11111111-1111-1111-1111-111111111111" }, { "name": "a", "workflowId": "11111111-1111-1111-1111-111111111111" }""", "Two actions are named a")]
    [InlineData("""{ "name": "a", "workflowId": "11111111-1111-1111-1111-111111111111", "timeoutSeconds": 90 }""", "1 to 60 seconds")]
    public void CodeComponent_WithBadActions_ShouldBeRefused(string actions, string error)
    {
        Parse(Page($$"""{ "id": "c", "type": "code", "code": "<p>x</p>", "actions": [ {{actions}} ] }"""), out var errors).Should().BeNull();
        errors.Should().Contain(e => e.Contains(error));
    }

    [Fact]
    public void CodeComponent_WithTooLongCode_ShouldBeRefused()
    {
        var code = new string('x', AppDefinition.MaxCodeLength + 1);

        Parse(Page($$"""{ "id": "c", "type": "code", "code": "{{code}}" }"""), out var errors).Should().BeNull();
        errors.Should().Contain(e => e.Contains("The code is at most"));
    }

    [Fact]
    public void Page_WithTooManyComponents_ShouldBeRefused()
    {
        var components = string.Join(", ", Enumerable.Range(1, AppDefinition.MaxComponents + 1).Select(i => $$"""{ "id": "t{{i}}", "type": "text", "text": "x" }"""));

        Parse(Page(components), out var errors).Should().BeNull();
        errors.Should().Contain(e => e.Contains("at most"));
    }

    [Fact]
    public void ButtonInput_ShouldBeKeptOnlyForButtons()
    {
        var page = Parse(Page($$"""
            { "id": "go", "type": "button", "workflowId": "{{_workflow}}", "input": { "mode": "full" } },
            { "id": "f", "type": "form", "workflowId": "{{_workflow}}", "input": { "mode": "full" } }
            """), out var errors);

        errors.Should().BeEmpty();
        page.Find("go").Input["mode"].GetValue<string>().Should().Be("full");
        page.Find("f").Input.Should().BeNull();

        AppDefinition.Read(page.ToJson()).Find("go").Input["mode"].GetValue<string>().Should().Be("full");
    }

    [Fact]
    public void Settings_ShouldBeCleaned()
    {
        var errors = new List<string>();
        var settings = new AppSettings { Roles = [" Ops ", "ops", ""], AllowedOrigins = ["https://Intranet.Example.com/", "https://intranet.example.com"] }.Check(errors);

        errors.Should().BeEmpty();
        settings.Roles.Should().Equal("Ops");
        settings.AllowedOrigins.Should().Equal("https://intranet.example.com");
    }

    [Theory]
    [InlineData("intranet.example.com")]
    [InlineData("https://example.com/path")]
    [InlineData("javascript:alert(1)")]
    public void Settings_WithBadOrigin_ShouldBeRefused(string origin)
    {
        var errors = new List<string>();

        new AppSettings { AllowedOrigins = [origin] }.Check(errors);

        errors.Should().ContainSingle(e => e.StartsWith("allowedOrigins"));
    }

    [Fact]
    public void Walk_ShouldReadPathsOfDataAndOfRunResults()
    {
        var data = JsonNode.Parse("""{ "order": { "lines": [1, 2] } }""");

        AppRuntimeService.Walk(data, null).ToJsonString().Should().Be(data.ToJsonString());
        AppRuntimeService.Walk(data, "order.lines").ToJsonString().Should().Be("[1,2]");

        // The results of a run are keyed by step: a path is looked for in each.
        var results = JsonNode.Parse("""{ "fetch": { "rows": [ { "a": 1 } ] } }""");

        AppRuntimeService.Walk(results, "rows").ToJsonString().Should().Be("""[{"a":1}]""");
        AppRuntimeService.Walk(JsonValue.Create(5), null).GetValue<int>().Should().Be(5);
        AppRuntimeService.Walk(null, "a").Should().BeNull();
    }

    [Fact]
    public void RunLimiter_ShouldCountRunsPerAppAndMinute()
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 16, 10, 0, 5, TimeSpan.Zero));
        var limiter = new AppRunLimiter(clock);
        var app = Guid.NewGuid();

        Enumerable.Range(0, AppRunLimiter.RunsPerMinute).Should().OnlyContain(_ => limiter.TryAcquire(app));
        limiter.TryAcquire(app).Should().BeFalse();
        limiter.TryAcquire(Guid.NewGuid()).Should().BeTrue("each app has its own share");

        clock.Now = clock.Now.AddMinutes(1);

        limiter.TryAcquire(app).Should().BeTrue("a new minute starts a new share");
    }

    [Fact]
    public void TokenPath_ShouldBeTheAppAddress() => AppTokenDto.GetPath("abc").Should().Be("/a/abc");

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
