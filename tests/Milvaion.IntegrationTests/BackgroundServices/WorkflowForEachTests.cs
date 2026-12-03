using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.CancelWorkflow;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Features.Workflows.WorkflowEvents;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Domain;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// ForEach nodes: a run of a workflow for every item, at most a number at once, and the results in the order of the items.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class WorkflowForEachTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    private static readonly JsonArray _orders = [new JsonObject { ["id"] = "a" }, new JsonObject { ["id"] = "b" }, new JsonObject { ["id"] = "c" }];

    [Fact]
    public async Task Items_ShouldRunAtMostTheConcurrencyAtOnce_AndGiveTheResultsInOrder()
    {
        await InitializeAsync();

        var child = await SeedChildAsync();
        var (parent, each, gate, handled) = await SeedParentAsync(child.Id, concurrency: 2);
        var runId = await TriggerAsync(parent, new JsonObject { ["orders"] = _orders.DeepClone() });

        await using var engine = await StartEngineAsync();

        // Two at once.
        (await WaitForChildrenAsync(runId, 2)).Select(c => c.ParentIteration).Should().BeEquivalentTo([1, 2]);
        await Task.Delay(1500);
        (await GetChildrenAsync(runId)).Should().HaveCount(2, "the concurrency is 2");

        var head = await WaitForStepRunAsync(runId, each, s => s.Status == WorkflowStepStatus.Running);
        head.Iteration.Should().Be(0);

        (await SendAsync("b", 20)).Should().Be(1);

        // The third starts when one ends.
        var third = (await WaitForChildrenAsync(runId, 3)).Single(c => c.ParentIteration == 3);
        JsonNode.Parse(third.Input)!["id"]!.GetValue<string>().Should().Be("c");

        await WaitForChildWaitAsync(third.Id);
        (await SendAsync("a", 10)).Should().Be(1);
        (await SendAsync("c", 30)).Should().Be(1);

        var done = await WaitForStepRunAsync(runId, each, s => s.Status == WorkflowStepStatus.Completed);
        done.Port.Should().Be("done");

        var results = JsonNode.Parse(done.Output)!.AsArray();
        results.Select(r => r!["go"]!["amount"]!.GetValue<int>()).Should().Equal(10, 20, 30);

        // steps.each.result[2].go.amount > 25
        (await WaitForStepRunAsync(runId, gate, s => s.Status == WorkflowStepStatus.Completed)).Port.Should().Be("true");
        (await WaitForStepRunAsync(runId, handled, s => s.Status == WorkflowStepStatus.Skipped)).Should().NotBeNull();

        // The run detail lists the items.
        await SeedRootUserAndSuperAdminRoleAsync();
        var root = await _factory.CreateClient().LoginAsync();
        var detail = JsonNode.Parse(await root.GetStringAsync($"/api/v1/workflows/runs/run?RunId={runId}"))!["data"]!["stepRuns"]!.AsArray();
        var items = detail.Single(s => (Guid)s!["workflowStepId"]! == each)!["iterations"]!.AsArray();

        items.Select(i => (int)i!["iteration"]!).Should().Equal(1, 2, 3);
        items.Should().OnlyContain(i => (Guid?)i!["childRunId"] != null);
    }

    [Fact]
    public async Task ItemThatCannotStart_ShouldFailTheNode_AfterTheOthers_ThroughItsErrorPort()
    {
        await InitializeAsync();

        var child = await SeedChildAsync();
        var (parent, each, gate, handled) = await SeedParentAsync(child.Id, concurrency: 5);

        // The second has no id, which the workflow's input schema requires.
        var orders = new JsonArray(new JsonObject { ["id"] = "x" }, new JsonObject { ["other"] = 1 });
        var runId = await TriggerAsync(parent, new JsonObject { ["orders"] = orders });

        await using var engine = await StartEngineAsync();

        var first = (await WaitForChildrenAsync(runId, 1)).Single();
        await WaitForChildWaitAsync(first.Id);

        (await WaitForStepRunAsync(runId, each, s => s.Status == WorkflowStepStatus.Running)).Should().NotBeNull("one item still runs");
        (await SendAsync("x", 5)).Should().Be(1);

        await AssertFailedAsync(runId, each);

        (await WaitForStepRunAsync(runId, handled, s => s.Status == WorkflowStepStatus.Completed)).Should().NotBeNull();
        (await WaitForRunAsync(runId, r => r.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running))).Status.Should().NotBe(WorkflowStatus.Failed, "the error port handles it");
    }

    [Fact]
    public async Task FailedItem_WithoutAnErrorEdge_ShouldFailTheRun_AndRecordTheNodeAsFailed()
    {
        await InitializeAsync();

        var child = await SeedChildAsync();
        var (parent, each, gate, _) = await SeedParentAsync(child.Id, concurrency: 5, errorEdge: false);
        var orders = new JsonArray(new JsonObject { ["id"] = "y" }, new JsonObject { ["other"] = 1 });
        var runId = await TriggerAsync(parent, new JsonObject { ["orders"] = orders });

        await using var engine = await StartEngineAsync();

        var first = (await WaitForChildrenAsync(runId, 1)).Single();
        await WaitForChildWaitAsync(first.Id);
        (await SendAsync("y", 5)).Should().Be(1);

        var run = await WaitForRunAsync(runId, r => r.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running));
        run.Status.Should().Be(WorkflowStatus.Failed);
        run.Error.Should().Contain("1 of 2 items failed");

        await AssertFailedAsync(runId, each);
        (await WaitForStepRunAsync(runId, gate, s => s.Status == WorkflowStepStatus.Skipped)).Port.Should().BeNull();
    }

    /// <summary>
    /// The node itself (iteration 0): failed through its error port, with the error, the list and its times.
    /// </summary>
    private async Task AssertFailedAsync(Guid runId, Guid each)
    {
        var failed = await WaitForStepRunAsync(runId, each, s => s.Status == WorkflowStepStatus.Failed);

        failed.Iteration.Should().Be(0);
        failed.Port.Should().Be("error");
        failed.Error.Should().StartWith("1 of 2 items failed. Item 2: The input does not fit");
        failed.StartedAt.Should().NotBeNull();
        failed.EndedAt.Should().NotBeNull().And.BeOnOrAfter(failed.StartedAt.Value);

        var results = JsonNode.Parse(failed.Output)!.AsArray();
        results[0]!["go"]!["amount"]!.GetValue<int>().Should().Be(5);
        results[1].Should().BeNull();
    }

    [Fact]
    public async Task LargeItems_ShouldKeepTheInputOfTheNodeInThePayloadStore()
    {
        await InitializeAsync();

        var child = await SeedChildAsync();
        var (parent, each, _, _) = await SeedParentAsync(child.Id, concurrency: 3, input: new JsonObject { ["id"] = "{{ item.id }}", ["a"] = "{{ item.blob }}", ["b"] = "{{ item.blob }}" });

        // Three items of 80 KB, each given twice to its run: the inputs of the runs are over the 256 KB a step run keeps.
        var blob = new string('z', 80 * 1024);
        var orders = new JsonArray([.. new[] { "p", "q", "r" }.Select(id => (JsonNode)new JsonObject { ["id"] = id, ["blob"] = blob })]);
        var runId = await TriggerAsync(parent, new JsonObject { ["orders"] = orders });

        await using var engine = await StartEngineAsync();

        var children = await WaitForChildrenAsync(runId, 3);
        children.Select(c => JsonNode.Parse(c.Input)!["id"]!.GetValue<string>()).Should().BeEquivalentTo(["p", "q", "r"]);

        var head = await WaitForStepRunAsync(runId, each, s => s.Status == WorkflowStepStatus.Running && s.InputRef != null);
        head.Input.Should().BeNull();

        foreach (var c in children)
            await WaitForChildWaitAsync(c.Id);

        foreach (var id in new[] { "p", "q", "r" })
            (await SendAsync(id, 1)).Should().Be(1);

        (await WaitForStepRunAsync(runId, each, s => s.Status == WorkflowStepStatus.Completed)).Port.Should().Be("done");
        (await GetDbContext().WorkflowPayloads.AsNoTracking().CountAsync(p => p.RunId == runId && p.SizeBytes > 400 * 1024)).Should().Be(1, "the input is stored once");
    }

    [Fact]
    public async Task NoItems_ShouldBeDoneAtOnce_WithAnEmptyList()
    {
        await InitializeAsync();

        var child = await SeedChildAsync();
        var (parent, each, _, _) = await SeedParentAsync(child.Id, concurrency: 2);
        var runId = await TriggerAsync(parent, new JsonObject { ["orders"] = new JsonArray() });

        await using var engine = await StartEngineAsync();

        var done = await WaitForStepRunAsync(runId, each, s => s.Status == WorkflowStepStatus.Completed);
        done.Port.Should().Be("done");
        done.Output.Should().Be("[]");
        (await GetChildrenAsync(runId)).Should().BeEmpty();
    }

    private async Task<int> SendAsync(string correlation, int amount)
        => (await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new SendWorkflowEventCommand { EventName = "child.go", Correlation = correlation, Payload = new JsonObject { ["amount"] = amount } })).Data;

    private async Task<List<WorkflowRun>> GetChildrenAsync(Guid runId)
        => await GetDbContext().WorkflowRuns.AsNoTracking().Where(r => r.ParentRunId == runId).ToListAsync();

    private async Task<List<WorkflowRun>> WaitForChildrenAsync(Guid runId, int count)
    {
        List<WorkflowRun> found = [];

        (await WaitForConditionAsync(async () => (found = await GetChildrenAsync(runId)).Count >= count, timeout: TimeSpan.FromSeconds(30), pollInterval: TimeSpan.FromMilliseconds(250))).Should().BeTrue($"{count} runs of items should start");

        return found;
    }

    private async Task<Workflow> SeedChildAsync()
    {
        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectDefaults.DefaultProjectId,
            Name = $"Item_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = 3600,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                InputSchema = JsonNode.Parse("""{"type":"object","required":["id"],"properties":{"id":{"type":"string"}}}""").AsObject(),
                Steps =
                [
                    new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "go", StepName = "Go", NodeType = WorkflowNodeType.WaitForEvent, Config = new JsonObject { ["eventName"] = "child.go", ["correlation"] = "{{ input.id }}" } },
                ],
                Edges = []
            }
        };

        var db = GetDbContext();
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        return workflow;
    }

    private static readonly JsonObject _defaultInput = new() { ["id"] = "{{ item.id }}" };

    private async Task<(Workflow Workflow, Guid Each, Guid Gate, Guid Handled)> SeedParentAsync(Guid childId, int concurrency, bool errorEdge = true, JsonObject input = null, bool defaultInput = true)
    {
        var eachId = Guid.CreateVersion7();
        var gateId = Guid.CreateVersion7();
        var handledId = Guid.CreateVersion7();

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectDefaults.DefaultProjectId,
            Name = $"Each_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = 3600,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps =
                [
                    new WorkflowStepDefinition
                    {
                        Id = eachId, Key = "each", StepName = "Each", NodeType = WorkflowNodeType.ForEach,
                        Config = new JsonObject { ["workflowId"] = childId.ToString(), ["items"] = "{{ input.orders }}", ["concurrency"] = concurrency },
                        Input = input ?? (defaultInput ? (JsonObject)_defaultInput.DeepClone() : null),
                    },
                    new WorkflowStepDefinition { Id = gateId, Key = "gate", StepName = "Gate", NodeType = WorkflowNodeType.Condition, Config = JsonNode.Parse("""{"expression":"{{ steps.each.result[2].go.amount > 25 }}"}""").AsObject() },
                    new WorkflowStepDefinition { Id = handledId, Key = "handled", StepName = "Handled", NodeType = WorkflowNodeType.Merge, Config = new JsonObject { ["mode"] = "any" } },
                ],
                Edges =
                [
                    new WorkflowEdgeDefinition { SourceStepId = eachId, TargetStepId = gateId, SourcePort = "done" },
                    .. errorEdge ? [new WorkflowEdgeDefinition { SourceStepId = eachId, TargetStepId = handledId, SourcePort = "error" }] : new List<WorkflowEdgeDefinition>(),
                ]
            }
        };

        var db = GetDbContext();
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        return (workflow, eachId, gateId, handledId);
    }

    private async Task<Guid> TriggerAsync(Workflow workflow, JsonObject input)
    {
        var response = await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "each", Input = input });

        response.IsSuccess.Should().BeTrue(response.Messages?.FirstOrDefault()?.Message);

        return response.Data.Id;
    }

    private async Task<RunningEngine> StartEngineAsync()
    {
        var engine = new WorkflowEngineService(_serviceProvider,
                                               Options.Create(new WorkflowEngineOptions { Enabled = true, PollingIntervalSeconds = 1, SweepIntervalSeconds = 1 }),
                                               _serviceProvider.GetRequiredService<ILoggerFactory>(),
                                               null);

        await engine.StartAsync(CancellationToken.None);

        return new RunningEngine(engine);
    }

    private sealed class RunningEngine(WorkflowEngineService engine) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await engine.StopAsync(CancellationToken.None);
            engine.Dispose();
        }
    }

    private async Task<WorkflowStepRun> WaitForChildWaitAsync(Guid childRunId)
    {
        WorkflowStepRun found = null;

        var reached = await WaitForConditionAsync(async () =>
        {
            found = await GetDbContext().WorkflowStepRuns.AsNoTracking().FirstOrDefaultAsync(s => s.RunId == childRunId && s.Status == WorkflowStepStatus.Running && s.EventName == "child.go");

            return found != null;
        }, timeout: TimeSpan.FromSeconds(30), pollInterval: TimeSpan.FromMilliseconds(250));

        reached.Should().BeTrue($"run {childRunId} should wait for its event");

        return found;
    }

    private async Task<WorkflowRun> WaitForRunAsync(Guid runId, Func<WorkflowRun, bool> predicate)
    {
        WorkflowRun found = null;

        var reached = await WaitForConditionAsync(async () =>
        {
            var run = await GetDbContext().WorkflowRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId);

            found = run != null && predicate(run) ? run : null;

            return found != null;
        }, timeout: TimeSpan.FromSeconds(30), pollInterval: TimeSpan.FromMilliseconds(250));

        reached.Should().BeTrue($"run {runId} should get there");

        return found;
    }

    private async Task<WorkflowStepRun> WaitForStepRunAsync(Guid runId, Guid stepId, Func<WorkflowStepRun, bool> predicate)
    {
        WorkflowStepRun found = null;

        var reached = await WaitForConditionAsync(async () =>
        {
            var stepRun = await GetDbContext().WorkflowStepRuns.AsNoTracking().FirstOrDefaultAsync(s => s.RunId == runId && s.StepId == stepId && s.Iteration == 0);

            found = stepRun != null && predicate(stepRun) ? stepRun : null;

            return found != null;
        }, timeout: TimeSpan.FromSeconds(30), pollInterval: TimeSpan.FromMilliseconds(250));

        reached.Should().BeTrue($"step {stepId} of run {runId} should get there");

        return found;
    }
}
