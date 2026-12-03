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
/// SubWorkflow nodes: the step starts a run of another workflow, waits for it and takes its results; a run that cannot
/// start fails the step; a run ends with the run that started it.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class WorkflowSubWorkflowTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    [Fact]
    public async Task ChildRun_ShouldGetTheInput_AndGiveItsResultsToTheStep()
    {
        await InitializeAsync();

        var child = await SeedChildAsync();
        var (parent, sub, gate, handled) = await SeedParentAsync(child.Id);
        var runId = await TriggerAsync(parent, new JsonObject { ["orderId"] = "o-1" });

        await using var engine = await StartEngineAsync();

        var waiting = await WaitForStepRunAsync(runId, sub, s => s.Status == WorkflowStepStatus.Running && s.ChildRunId != null);
        var childRun = await GetDbContext().WorkflowRuns.AsNoTracking().SingleAsync(r => r.Id == waiting.ChildRunId);

        childRun.WorkflowId.Should().Be(child.Id);
        childRun.ParentRunId.Should().Be(runId);
        childRun.ParentStepId.Should().Be(sub);
        childRun.Depth.Should().Be(1);
        JsonNode.Parse(childRun.Input)!["id"]!.GetValue<string>().Should().Be("o-1");

        (await WaitForChildWaitAsync(childRun.Id)).Correlation.Should().Be("o-1");
        (await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new SendWorkflowEventCommand { EventName = "child.go", Correlation = "o-1", Payload = new JsonObject { ["amount"] = 5 } })).Data.Should().Be(1);

        var done = await WaitForStepRunAsync(runId, sub, s => s.Status == WorkflowStepStatus.Completed);
        done.Port.Should().Be("success");
        JsonNode.Parse(done.Output)!["go"]!["amount"]!.GetValue<int>().Should().Be(5);

        // The condition reads the results of the run: steps.sub.result.go.amount > 1.
        (await WaitForStepRunAsync(runId, gate, s => s.Status == WorkflowStepStatus.Completed)).Port.Should().Be("true");
        (await WaitForStepRunAsync(runId, handled, s => s.Status == WorkflowStepStatus.Skipped)).Should().NotBeNull();
        (await WaitForRunAsync(runId, r => r.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running))).Status.Should().BeOneOf(WorkflowStatus.Completed, WorkflowStatus.PartiallyCompleted);
    }

    [Fact]
    public async Task LargeResults_ShouldGoToThePayloadStore_AndStillBeReadable()
    {
        await InitializeAsync();

        // Two results of 200 KB each: together over the 256 KB a step run keeps.
        var child = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectDefaults.DefaultProjectId,
            Name = $"Big_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = 3600,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps =
                [
                    new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "go", StepName = "Go", NodeType = WorkflowNodeType.WaitForEvent, Config = new JsonObject { ["eventName"] = "child.go", ["correlation"] = "{{ input.id }}" } },
                    new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "more", StepName = "More", NodeType = WorkflowNodeType.WaitForEvent, Config = new JsonObject { ["eventName"] = "child.more", ["correlation"] = "{{ input.id }}" } },
                ],
                Edges = []
            }
        };

        var db = GetDbContext();
        db.Workflows.Add(child);
        await db.SaveChangesAsync();

        var (parent, sub, gate, _) = await SeedParentAsync(child.Id);
        var runId = await TriggerAsync(parent, new JsonObject { ["orderId"] = "big" });

        await using var engine = await StartEngineAsync();

        var waiting = await WaitForStepRunAsync(runId, sub, s => s.Status == WorkflowStepStatus.Running && s.ChildRunId != null);
        await WaitForChildWaitAsync(waiting.ChildRunId.Value);

        var mediator = _serviceProvider.GetRequiredService<MediatR.IMediator>();
        var text = new string('x', 200 * 1024);

        (await mediator.Send(new SendWorkflowEventCommand { EventName = "child.more", Correlation = "big", Payload = new JsonObject { ["text"] = text } })).Data.Should().Be(1);
        (await mediator.Send(new SendWorkflowEventCommand { EventName = "child.go", Correlation = "big", Payload = new JsonObject { ["amount"] = 9, ["text"] = text } })).Data.Should().Be(1);

        var done = await WaitForStepRunAsync(runId, sub, s => s.Status == WorkflowStepStatus.Completed);
        done.Output.Should().BeNull();
        done.PayloadRef.Should().StartWith("db:");

        var payload = await GetDbContext().WorkflowPayloads.AsNoTracking().SingleAsync(p => p.RunId == runId);
        payload.SizeBytes.Should().BeGreaterThan(400 * 1024);

        // The condition reads it: steps.sub.result.go.amount > 1.
        (await WaitForStepRunAsync(runId, gate, s => s.Status == WorkflowStepStatus.Completed)).Port.Should().Be("true");

        await SeedRootUserAndSuperAdminRoleAsync();
        var root = await _factory.CreateClient().LoginAsync();
        var detail = JsonNode.Parse(await root.GetStringAsync($"/api/v1/workflows/runs/run?RunId={runId}"))!["data"]!["stepRuns"]!.AsArray();
        var output = JsonNode.Parse((string)detail.Single(s => (Guid)s!["workflowStepId"]! == sub)!["outputData"]!)!;

        output["go"]!["amount"]!.GetValue<int>().Should().Be(9);
        output["more"]!["text"]!.GetValue<string>().Should().HaveLength(text.Length);
    }

    [Fact]
    public async Task ChildRun_ThatCannotStart_ShouldFailTheStep_ThroughItsErrorPort()
    {
        await InitializeAsync();

        var child = await SeedChildAsync();
        var (parent, sub, gate, handled) = await SeedParentAsync(child.Id, input: new JsonObject { ["other"] = "x" });
        var runId = await TriggerAsync(parent, new JsonObject { ["orderId"] = "o-2" });

        await using var engine = await StartEngineAsync();

        var failed = await WaitForStepRunAsync(runId, sub, s => s.Status == WorkflowStepStatus.Failed);
        failed.Error.Should().Contain("does not fit");
        failed.ChildRunId.Should().BeNull();

        (await WaitForStepRunAsync(runId, handled, s => s.Status == WorkflowStepStatus.Completed)).Should().NotBeNull();
        (await WaitForStepRunAsync(runId, gate, s => s.Status == WorkflowStepStatus.Skipped)).Should().NotBeNull();
        (await WaitForRunAsync(runId, r => r.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running))).Status.Should().NotBe(WorkflowStatus.Failed, "the error port handles the failure");
        (await GetDbContext().WorkflowRuns.AsNoTracking().CountAsync(r => r.ParentRunId == runId)).Should().Be(0);
    }

    [Fact]
    public async Task Workflow_OfAnotherProject_ShouldNotRun()
    {
        await InitializeAsync();

        var db = GetDbContext();
        var other = new Project { Slug = $"other-{Guid.CreateVersion7():N}"[..20], Name = "Other", CreationDate = DateTime.UtcNow, CreatorUserName = GlobalConstant.SystemUsername };
        db.Projects.Add(other);
        await db.SaveChangesAsync();

        var child = await SeedChildAsync(other.Id);
        var (parent, sub, _, handled) = await SeedParentAsync(child.Id);
        var runId = await TriggerAsync(parent, new JsonObject { ["orderId"] = "o-4" });

        await using var engine = await StartEngineAsync();

        (await WaitForStepRunAsync(runId, sub, s => s.Status == WorkflowStepStatus.Failed)).Error.Should().Contain("does not exist in this project");
        (await WaitForStepRunAsync(runId, handled, s => s.Status == WorkflowStepStatus.Completed)).Should().NotBeNull();
        (await GetDbContext().WorkflowRuns.AsNoTracking().IgnoreQueryFilters().CountAsync(r => r.WorkflowId == child.Id)).Should().Be(0);
    }

    [Fact]
    public async Task FailedChildRun_WithoutAnErrorEdge_ShouldFailTheRun_AndRecordTheStepAsFailed()
    {
        await InitializeAsync();

        // The child fails at once: its own step names a workflow that does not exist.
        var child = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectDefaults.DefaultProjectId,
            Name = $"Failing_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = 3600,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps = [new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "nested", StepName = "Nested", NodeType = WorkflowNodeType.SubWorkflow, Config = new JsonObject { ["workflowId"] = Guid.CreateVersion7().ToString() } }],
                Edges = []
            }
        };

        var db = GetDbContext();
        db.Workflows.Add(child);
        await db.SaveChangesAsync();

        var (parent, sub, gate, _) = await SeedParentAsync(child.Id, errorEdge: false);
        var runId = await TriggerAsync(parent, new JsonObject { ["orderId"] = "o-5" });

        await using var engine = await StartEngineAsync();

        var run = await WaitForRunAsync(runId, r => r.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running));
        run.Status.Should().Be(WorkflowStatus.Failed);

        var failed = await WaitForStepRunAsync(runId, sub, s => s.Status == WorkflowStepStatus.Failed);
        failed.Port.Should().Be("error");
        failed.Error.Should().Contain("does not exist in this project");
        failed.ChildRunId.Should().NotBeNull();
        failed.StartedAt.Should().NotBeNull();
        failed.EndedAt.Should().NotBeNull();
        (await WaitForStepRunAsync(runId, gate, s => s.Status == WorkflowStepStatus.Skipped)).Should().NotBeNull();
    }

    [Fact]
    public async Task CancellingTheParent_ShouldCancelTheChildRun()
    {
        await InitializeAsync();

        var child = await SeedChildAsync();
        var (parent, sub, _, _) = await SeedParentAsync(child.Id);
        var runId = await TriggerAsync(parent, new JsonObject { ["orderId"] = "o-3" });

        await using var engine = await StartEngineAsync();

        var waiting = await WaitForStepRunAsync(runId, sub, s => s.Status == WorkflowStepStatus.Running && s.ChildRunId != null);
        await WaitForChildWaitAsync(waiting.ChildRunId.Value);

        (await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new CancelWorkflowCommand { WorkflowRunId = runId, Reason = "stop" })).IsSuccess.Should().BeTrue();

        var childRun = await WaitForRunAsync(waiting.ChildRunId.Value, r => r.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running));
        childRun.Status.Should().Be(WorkflowStatus.Cancelled);
        childRun.Error.Should().Contain("started it has ended");
    }

    private async Task<Workflow> SeedChildAsync(int? projectId = null)
    {
        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId ?? ProjectDefaults.DefaultProjectId,
            Name = $"Child_{Guid.CreateVersion7():N}",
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

    private async Task<(Workflow Workflow, Guid Sub, Guid Gate, Guid Handled)> SeedParentAsync(Guid childId, JsonObject input = null, bool errorEdge = true)
    {
        var subId = Guid.CreateVersion7();
        var gateId = Guid.CreateVersion7();
        var handledId = Guid.CreateVersion7();

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectDefaults.DefaultProjectId,
            Name = $"Parent_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = 3600,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps =
                [
                    new WorkflowStepDefinition { Id = subId, Key = "sub", StepName = "Sub", NodeType = WorkflowNodeType.SubWorkflow, Config = new JsonObject { ["workflowId"] = childId.ToString() }, Input = input ?? new JsonObject { ["id"] = "{{ input.orderId }}" } },
                    new WorkflowStepDefinition { Id = gateId, Key = "gate", StepName = "Gate", NodeType = WorkflowNodeType.Condition, Config = JsonNode.Parse("""{"expression":"{{ steps.sub.result.go.amount > 1 }}"}""").AsObject() },
                    new WorkflowStepDefinition { Id = handledId, Key = "handled", StepName = "Handled", NodeType = WorkflowNodeType.Merge, Config = new JsonObject { ["mode"] = "any" } },
                ],
                Edges =
                [
                    new WorkflowEdgeDefinition { SourceStepId = subId, TargetStepId = gateId, SourcePort = "success" },
                    .. errorEdge ? [new WorkflowEdgeDefinition { SourceStepId = subId, TargetStepId = handledId, SourcePort = "error" }] : new List<WorkflowEdgeDefinition>(),
                ]
            }
        };

        var db = GetDbContext();
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        return (workflow, subId, gateId, handledId);
    }

    private async Task<Guid> TriggerAsync(Workflow workflow, JsonObject input)
    {
        var response = await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "sub", Input = input });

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
