using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Milvaion.Operator.Appliers;
using Milvaion.Operator.Kubernetes;
using Milvaion.Operator.Reconciliation;
using Milvaion.Operator.Resources;

namespace Milvaion.Operator.Tests;

public class DocumentTests
{
    [Fact]
    public void Render_MakesTheCliDocument_WithSortedKeys()
    {
        var job = Resources.Job(spec: """{"worker":"w","jobData":{"b":1,"a":[{"z":1,"y":2}]},"cron":"* * * * * *"}""");

        var text = DocumentRenderer.Render(job);

        text.Should().Be("""{"apiVersion":"milvaion/v1","kind":"Job","metadata":{"name":"nightly"},"spec":{"cron":"* * * * * *","jobData":{"a":[{"y":2,"z":1}],"b":1},"worker":"w"}}""");
    }

    [Fact]
    public void Render_UsesTheNameAnnotation_AndTheWorkflowKind()
    {
        var workflow = Resources.Make(ResourceKinds.Workflow, "order-sync", 1, """{"steps":[]}""",
                                      new() { [ResourceKinds.NameAnnotation] = "Order Sync (EU)" }, false, null);

        var document = JsonNode.Parse(DocumentRenderer.Render(workflow))!;

        document["kind"]!.GetValue<string>().Should().Be("Workflow");
        document["metadata"]!["name"]!.GetValue<string>().Should().Be("Order Sync (EU)");
        workflow.ManagedTag.Should().Be("k8s:jobs/order-sync");
    }

    [Fact]
    public void FromJson_ReadsMetadataSpecAndStatus()
    {
        var json = """
        {
          "apiVersion": "milvaion.com/v1alpha1",
          "kind": "MilvaionJob",
          "metadata": {
            "name": "nightly", "namespace": "jobs", "uid": "abc", "resourceVersion": "42", "generation": 7,
            "deletionTimestamp": "2026-12-16T22:00:00Z",
            "finalizers": ["milvaion.com/cleanup", "other"],
            "annotations": {"milvaion.com/allow-replace": "TRUE"}
          },
          "spec": {"worker": "w"},
          "status": {"phase": "Ready", "appliedGeneration": 6, "failures": 2, "lastError": null}
        }
        """;

        var resource = MilvaionResource.FromJson(JsonDocument.Parse(json).RootElement);

        resource.Kind.Should().Be(ResourceKinds.Job);
        resource.Key.Should().Be("jobs/nightly");
        resource.Generation.Should().Be(7);
        resource.ResourceVersion.Should().Be("42");
        resource.Deleting.Should().BeTrue();
        resource.Finalizers.Should().Equal("milvaion.com/cleanup", "other");
        resource.Flag(ResourceKinds.AllowReplaceAnnotation).Should().BeTrue();
        resource.Spec["worker"]!.GetValue<string>().Should().Be("w");
        resource.Status.Phase.Should().Be("Ready");
        resource.Status.AppliedGeneration.Should().Be(6);
        resource.Status.Failures.Should().Be(2);
    }

    [Fact]
    public void FromJson_IgnoresOtherKinds()
        => MilvaionResource.FromJson(JsonDocument.Parse("""{"kind":"ConfigMap","metadata":{"name":"x"}}""").RootElement).Should().BeNull();

    [Fact]
    public void WorkQueue_KeepsOneCopyPerResource_TheNewest()
    {
        var queue = new WorkQueue();
        var first = Resources.Job(generation: 1);
        var second = Resources.Job(generation: 2);
        var other = Resources.Job(name: "other");

        queue.Enqueue(first);
        queue.Enqueue(other);
        queue.Enqueue(second);

        queue.Count.Should().Be(2);
        queue.TryDequeue().Generation.Should().Be(2);
        queue.TryDequeue().Name.Should().Be("other");
        queue.TryDequeue().Should().BeNull();

        queue.Enqueue(first);
        queue.TryDequeue().Should().BeSameAs(first);
    }
}

public class CliApplierTests
{
    private readonly FakeRunner _runner = new();

    private CliApplier Applier() => new(_runner, Options.Create(new OperatorOptions
    {
        MilvaionUrl = "http://milvaion-api.milvaion",
        ApiKey = "key-1",
        Project = "billing",
        CliPath = "/usr/local/bin/milvaion",
        CommandTimeoutSeconds = 30,
    }));

    [Fact]
    public async Task Apply_PipesTheDocument_ToApplyWithTheResourcesOwnTag()
    {
        var job = Resources.Job();

        var result = await Applier().ApplyAsync(job, default);

        _runner.FileName.Should().Be("/usr/local/bin/milvaion");
        _runner.Arguments.Should().Equal("apply", "-f", "-", "--prune", "--managed-tag", "k8s:jobs/nightly");
        _runner.Input.Should().Be(DocumentRenderer.Render(job));
        _runner.Environment["MILVAION_URL"].Should().Be("http://milvaion-api.milvaion");
        _runner.Environment["MILVAION_API_KEY"].Should().Be("key-1");
        _runner.Environment["MILVAION_PROJECT"].Should().Be("billing");
        _runner.Environment.Should().ContainKey("MILVAION_CONFIG");
        result.Message.Should().Be("created  job nightly (1)");
    }

    [Fact]
    public async Task Apply_PassesTheAnnotatedFlags()
    {
        var job = Resources.Job(annotations: new()
        {
            [ResourceKinds.AllowReplaceAnnotation] = "true",
            [ResourceKinds.ForceAnnotation] = "true",
        });

        await Applier().ApplyAsync(job, default);

        _runner.Arguments.Should().Contain(["--force", "--allow-replace"]);
    }

    [Fact]
    public async Task Delete_AppliesNothing_WithPruneAndForce()
    {
        var job = Resources.Job(annotations: new() { [ResourceKinds.AllowReplaceAnnotation] = "true" });

        await Applier().DeleteAsync(job, default);

        _runner.Input.Should().BeEmpty();
        _runner.Arguments.Should().Equal("apply", "-f", "-", "--prune", "--managed-tag", "k8s:jobs/nightly", "--force");
    }

    [Fact]
    public async Task FailedRun_ThrowsTheCliError()
    {
        _runner.Result = new ProcessResult(1, "~ replace nightly\n", "Error: 1 job(s) need to be replaced, which deletes their run history; re-run with --allow-replace\n");

        var act = () => Applier().ApplyAsync(Resources.Job(), default);

        (await act.Should().ThrowAsync<ApplyException>()).Which.Message.Should().Be("1 job(s) need to be replaced, which deletes their run history; re-run with --allow-replace");
    }

    [Fact]
    public void Render_ChangesWithTheFlags()
    {
        var plain = Applier().Render(Resources.Job());
        var forced = Applier().Render(Resources.Job(annotations: new() { [ResourceKinds.ForceAnnotation] = "true" }));

        forced.Should().NotBe(plain);
    }

    [Fact]
    public void Summarize_ListsChanges_OrTheLastLine()
    {
        CliApplier.Summarize("No changes. 1 item(s) up to date.\n").Should().Be("No changes. 1 item(s) up to date.");
        CliApplier.Summarize("~ updated  job a\r\n+ created  workflow b (9)\nApplied 2 change(s).\n").Should().Be("updated  job a; created  workflow b (9)");
    }
}

public class CalendarApplierTests
{
    private readonly FakeApi _api = new();

    [Fact]
    public void Parse_AcceptsWeekdayNamesAndNumbers_AndSorts()
    {
        var calendar = Resources.Calendar("""
        {
          "description": "Public holidays",
          "dates": ["2027-01-01", "2026-12-31", "2027-01-01"],
          "dateRanges": [{"start": "2027-08-01", "end": "2027-08-15", "label": "Shutdown"}],
          "weekdays": ["Saturday", "sun", 0]
        }
        """);

        var body = CalendarApplier.Parse(calendar);

        body.Name.Should().Be("holidays");
        body.Description.Should().Be("Public holidays");
        body.Dates.Should().Equal(new DateOnly(2026, 12, 31), new DateOnly(2027, 1, 1));
        body.DateRanges.Should().ContainSingle().Which.Label.Should().Be("Shutdown");
        body.Weekdays.Should().Equal(0, 6);
    }

    [Theory]
    [InlineData("""{"dates":["01/02/2027"]}""", "not a date")]
    [InlineData("""{"weekdays":["Funday"]}""", "not a weekday")]
    [InlineData("""{"weekdays":[7]}""", "not a weekday")]
    [InlineData("""{"dateRanges":[{"start":"2027-02-02","end":"2027-02-01"}]}""", "is before")]
    [InlineData("""{"days":["2027-02-02"]}""", "unknown field(s) days")]
    [InlineData("""{"dates":"2027-02-02"}""", "must be a list")]
    public void Parse_RejectsInvalidSpecs(string spec, string error)
    {
        var act = () => CalendarApplier.Parse(Resources.Calendar(spec));

        act.Should().Throw<ApplyException>().Which.Message.Should().Contain(error);
    }

    [Fact]
    public async Task Apply_CreatesAMissingCalendar()
    {
        _api.Responses["PATCH /exclusioncalendars"] = new JsonArray();
        _api.Responses["POST /exclusioncalendars/calendar"] = JsonValue.Create("0193f0a2-0000-7000-8000-000000000001");

        var result = await new CalendarApplier(_api).ApplyAsync(Resources.Calendar("""{"weekdays":[6]}"""), default);

        result.MilvaionId.Should().Be("0193f0a2-0000-7000-8000-000000000001");
        result.Message.Should().Be("created calendar holidays");
        _api.Requests.Last().Body.Should().Contain("\"name\":\"holidays\"").And.Contain("\"weekdays\":[6]");
    }

    [Fact]
    public async Task Apply_FindsByName_AndUpdatesOnlyWhenDifferent()
    {
        var id = "0193f0a2-0000-7000-8000-000000000002";
        _api.Responses["PATCH /exclusioncalendars"] = JsonNode.Parse($$"""[{"id":"{{id}}","name":"Holidays"},{"id":"x","name":"holidays-2"}]""");
        _api.Responses[$"GET /exclusioncalendars/calendar?CalendarId={id}"] = JsonNode.Parse($$"""{"id":"{{id}}","name":"holidays","dates":["2027-01-01"],"dateRanges":[],"weekdays":[6]}""");
        var applier = new CalendarApplier(_api);

        var same = await applier.ApplyAsync(Resources.Calendar("""{"dates":["2027-01-01"],"weekdays":["Saturday"]}"""), default);
        same.Message.Should().Be("calendar holidays up to date");
        _api.Requests.Should().NotContain(r => r.Method == HttpMethod.Put);

        var changed = await applier.ApplyAsync(Resources.Calendar("""{"dates":["2027-01-01","2027-04-23"],"weekdays":["Saturday"]}"""), default);
        changed.Message.Should().Be("updated calendar holidays");
        changed.MilvaionId.Should().Be(id);
        _api.Requests.Last().Method.Should().Be(HttpMethod.Put);
        _api.Requests.Last().Body.Should().Contain($"\"id\":\"{id}\"").And.Contain("2027-04-23");
    }

    [Fact]
    public async Task Delete_OnlyDeletesTheCalendarTheStatusOwns()
    {
        var id = "0193f0a2-0000-7000-8000-000000000003";
        var applier = new CalendarApplier(_api);

        await applier.DeleteAsync(Resources.Calendar("{}"), default);
        _api.Requests.Should().BeEmpty();

        _api.Responses[$"GET /exclusioncalendars/calendar?CalendarId={id}"] = JsonNode.Parse($$"""{"id":"{{id}}","name":"holidays"}""");
        await applier.DeleteAsync(Resources.Calendar("{}", status: new ResourceStatus { MilvaionId = id }), default);

        _api.Requests.Last().Should().Be((HttpMethod.Delete, $"/exclusioncalendars/calendar?CalendarId={id}", (string)null));
    }

    [Fact]
    public async Task Delete_OfAnAlreadyDeletedCalendar_Succeeds()
    {
        var id = "0193f0a2-0000-7000-8000-000000000004";

        await new CalendarApplier(_api).DeleteAsync(Resources.Calendar("{}", status: new ResourceStatus { MilvaionId = id }), default);

        _api.Requests.Should().ContainSingle().Which.Method.Should().Be(HttpMethod.Get);
    }
}
