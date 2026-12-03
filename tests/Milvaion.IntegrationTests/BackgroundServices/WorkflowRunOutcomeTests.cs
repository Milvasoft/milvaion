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
/// How a run ends: a branch that is not taken does not make it partial.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class WorkflowRunOutcomeTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    [Fact]
    public async Task BranchNotTaken_ShouldLeaveTheRunCompleted()
    {
        await InitializeAsync();

        var job = await SeedScheduledJobAsync($"BranchJob_{Guid.CreateVersion7():N}");
        var gateId = Guid.CreateVersion7();
        var waitId = Guid.CreateVersion7();
        var taskId = Guid.CreateVersion7();

        // The condition takes true: the Delay runs, and the Task on the false branch is skipped.
        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectDefaults.DefaultProjectId,
            Name = $"Branch_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = 3600,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps =
                [
                    new WorkflowStepDefinition { Id = gateId, Key = "gate", StepName = "Gate", NodeType = WorkflowNodeType.Condition, Config = JsonNode.Parse("""{"expression":"{{ input.go }}"}""").AsObject() },
                    new WorkflowStepDefinition { Id = waitId, Key = "wait", StepName = "Wait", NodeType = WorkflowNodeType.Delay, Config = new JsonObject { ["seconds"] = 0 } },
                    new WorkflowStepDefinition { Id = taskId, Key = "work", StepName = "Work", NodeType = WorkflowNodeType.Task, JobId = job.Id },
                ],
                Edges =
                [
                    new WorkflowEdgeDefinition { SourceStepId = gateId, TargetStepId = waitId, SourcePort = "true" },
                    new WorkflowEdgeDefinition { SourceStepId = gateId, TargetStepId = taskId, SourcePort = "false" },
                ]
            }
        };

        var db = GetDbContext();
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        var runId = await TriggerAsync(workflow, new JsonObject { ["go"] = true });

        await using var engine = await StartEngineAsync();

        var run = await WaitForRunAsync(runId, r => r.Status is not (WorkflowStatus.Pending or WorkflowStatus.Running));
        run.Status.Should().Be(WorkflowStatus.Completed, "the step that was skipped was on a branch the run did not take");
        (await GetDbContext().JobOccurrences.AsNoTracking().SingleAsync(o => o.WorkflowRunId == runId)).StepStatus.Should().Be(WorkflowStepStatus.Skipped);
    }

    [Fact]
    public async Task StepOccurrences_ShouldBeNamedAfterTheirJob_WhenTheRunIsCreated()
    {
        await InitializeAsync();

        var job = await SeedScheduledJobAsync($"NamedJob_{Guid.CreateVersion7():N}");
        var taskId = Guid.CreateVersion7();

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectDefaults.DefaultProjectId,
            Name = $"Named_{Guid.CreateVersion7():N}",
            IsActive = true,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps = [new WorkflowStepDefinition { Id = taskId, Key = "work", StepName = "Work", NodeType = WorkflowNodeType.Task, JobId = job.Id }],
                Edges = []
            }
        };

        var db = GetDbContext();
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        // Scheduled for later: the engine has not touched it, only the trigger has.
        var response = await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "named", ExecuteAt = DateTime.UtcNow.AddHours(1) });
        response.IsSuccess.Should().BeTrue();

        var occurrence = await GetDbContext().JobOccurrences.AsNoTracking().SingleAsync(o => o.WorkflowRunId == response.Data.Id);
        occurrence.JobName.Should().Be(job.JobNameInWorker);
        occurrence.JobDisplayName.Should().Be(job.DisplayName);
    }

    [Theory]
    [InlineData("runId")]
    [InlineData("workflowRunId")]
    public async Task RunDetail_ShouldTakeTheRunIdUnderEitherName(string parameter)
    {
        await InitializeAsync();

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            ProjectId = ProjectDefaults.DefaultProjectId,
            Name = $"Lookup_{Guid.CreateVersion7():N}",
            IsActive = true,
            Definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps = [new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "wait", StepName = "Wait", NodeType = WorkflowNodeType.Delay, Config = new JsonObject { ["seconds"] = 60 } }],
                Edges = []
            }
        };

        var db = GetDbContext();
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        var runId = await TriggerAsync(workflow, new JsonObject());

        await SeedRootUserAndSuperAdminRoleAsync();
        var client = await _factory.CreateClient().LoginAsync();
        var answer = JsonNode.Parse(await client.GetStringAsync($"/api/v1/workflows/runs/run?{parameter}={runId}"))!;

        ((bool)answer["isSuccess"]!).Should().BeTrue(answer.ToJsonString());
        ((Guid)answer["data"]!["id"]!).Should().Be(runId);
    }

    private async Task<Guid> TriggerAsync(Workflow workflow, JsonObject input)
    {
        var response = await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "branch", Input = input });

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
