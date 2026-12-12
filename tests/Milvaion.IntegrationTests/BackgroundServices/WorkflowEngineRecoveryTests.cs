using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Messaging;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.Infrastructure.Telemetry;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Utils;
using RabbitMQ.Client;
using System.Text;
using System.Text.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// Workflow runs end to end against real Postgres and RabbitMQ, and the engine's recovery from runs whose step
/// occurrences were left in a state it could not move on from.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class WorkflowEngineRecoveryTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    /// <summary>
    /// The 1.6.0 regression: the status tracker's partial update cleared WorkflowStepId, so the engine never
    /// dispatched the second step. Runs both services and lets the worker side report through RabbitMQ.
    /// </summary>
    [Fact]
    public async Task TwoStepWorkflow_ThroughStatusTracker_ShouldRunBothStepsAndComplete()
    {
        await InitializeAsync();
        await PurgeAllQueuesAsync();

        var job1 = await SeedScheduledJobAsync($"E2EStep1_{Guid.CreateVersion7():N}");
        var job2 = await SeedScheduledJobAsync($"E2EStep2_{Guid.CreateVersion7():N}");
        var (workflow, step1Id, step2Id) = await SeedTwoStepWorkflowAsync(job1.Id, job2.Id);

        var mediator = _serviceProvider.GetRequiredService<MediatR.IMediator>();
        var trigger = await mediator.Send(new Milvaion.Application.Features.Workflows.TriggerWorkflow.TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "E2E" });
        var runId = trigger.Data.Id;

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(90));

        var engine = CreateWorkflowEngineService();
        var tracker = CreateStatusTrackerService();
        await engine.StartAsync(cts.Token);
        await tracker.StartAsync(cts.Token);

        var step1 = await WaitForStepAsync(runId, step1Id, o => o.StepStatus == WorkflowStepStatus.Running, cts.Token);
        step1.Should().NotBeNull("the engine should dispatch the first step");

        await ReportAsync(step1, JobOccurrenceStatus.Running, cts.Token);
        await ReportAsync(step1, JobOccurrenceStatus.Completed, cts.Token, result: "{\"ok\":true}");

        var step2 = await WaitForStepAsync(runId, step2Id, o => o.StepStatus == WorkflowStepStatus.Running, cts.Token);
        step2.Should().NotBeNull("the second step should be dispatched once the first completes");

        // The tracker's write must not have unbound the completed step.
        var completedStep1 = await GetDbContext().JobOccurrences.AsNoTracking().FirstAsync(o => o.Id == step1.Id, cts.Token);
        completedStep1.WorkflowStepId.Should().Be(step1Id);
        completedStep1.StepStatus.Should().Be(WorkflowStepStatus.Completed);

        await ReportAsync(step2, JobOccurrenceStatus.Running, cts.Token);
        await ReportAsync(step2, JobOccurrenceStatus.Completed, cts.Token);

        var completed = await WaitForRunAsync(runId, WorkflowStatus.Completed, cts.Token);

        await engine.StopAsync(CancellationToken.None);
        await tracker.StopAsync(CancellationToken.None);

        completed.Should().BeTrue("the run should complete once both steps completed");

        var occurrences = await GetDbContext().JobOccurrences.AsNoTracking().Where(o => o.WorkflowRunId == runId).ToListAsync(CancellationToken.None);
        occurrences.Should().HaveCount(2);
        occurrences.Should().OnlyContain(o => o.WorkflowStepId != null && o.StepStatus == WorkflowStepStatus.Completed);
        occurrences.Should().OnlyContain(o => o.JobVersion > 0, "the tracker must not reset columns it does not own");
    }

    [Fact]
    public async Task RerunFromFailedStep_ShouldKeepTheCompletedStepAndRunTheOther()
    {
        await InitializeAsync();

        var job1 = await SeedScheduledJobAsync($"Rerun1_{Guid.CreateVersion7():N}");
        var job2 = await SeedScheduledJobAsync($"Rerun2_{Guid.CreateVersion7():N}");
        var (workflow, step1Id, step2Id) = await SeedTwoStepWorkflowAsync(job1.Id, job2.Id);

        var runId = await SeedRunningRunAsync(workflow,
                                              (step1Id, job1, WorkflowStepStatus.Completed, JobOccurrenceStatus.Completed),
                                              (step2Id, job2, WorkflowStepStatus.Failed, JobOccurrenceStatus.Failed));

        var dbContext = GetDbContext();

        await dbContext.JobOccurrences.Where(o => o.WorkflowRunId == runId && o.WorkflowStepId == step1Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.Result, "kept"));

        var mediator = _serviceProvider.GetRequiredService<MediatR.IMediator>();
        var command = new Milvaion.Application.Features.Workflows.RerunWorkflow.RerunWorkflowCommand { RunId = runId, FromStepId = step2Id };

        (await mediator.Send(command)).IsSuccess.Should().BeFalse("the run has not finished");

        await dbContext.WorkflowRuns.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, WorkflowStatus.Failed).SetProperty(r => r.Input, "{\"id\": 7}"));

        var rerun = await mediator.Send(command);

        rerun.IsSuccess.Should().BeTrue();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        var engine = CreateWorkflowEngineService();
        await engine.StartAsync(cts.Token);

        var step2 = await WaitForStepAsync(rerun.Data.Id, step2Id, o => o.StepStatus == WorkflowStepStatus.Running, cts.Token);

        await engine.StopAsync(CancellationToken.None);

        step2.Should().NotBeNull("the failed step runs again");
        step2.ReusedFromOccurrenceId.Should().BeNull();

        var run = await GetDbContext().WorkflowRuns.AsNoTracking().Include(r => r.StepOccurrences).FirstAsync(r => r.Id == rerun.Data.Id, CancellationToken.None);
        var original = await GetDbContext().JobOccurrences.AsNoTracking().FirstAsync(o => o.WorkflowRunId == runId && o.WorkflowStepId == step1Id, CancellationToken.None);
        var step1 = run.StepOccurrences.Single(o => o.WorkflowStepId == step1Id);

        run.RerunOfRunId.Should().Be(runId);
        run.Input.Should().Contain("7");
        step1.StepStatus.Should().Be(WorkflowStepStatus.Completed);
        step1.Result.Should().Be("kept");
        step1.ReusedFromOccurrenceId.Should().Be(original.Id);

        // Without a step every step runs.
        var all = await mediator.Send(new Milvaion.Application.Features.Workflows.RerunWorkflow.RerunWorkflowCommand { RunId = runId });

        all.IsSuccess.Should().BeTrue();
        (await GetDbContext().JobOccurrences.AsNoTracking().Where(o => o.WorkflowRunId == all.Data.Id).ToListAsync(CancellationToken.None)).Should().HaveCount(2).And.OnlyContain(o => o.StepStatus == WorkflowStepStatus.Pending);
    }

    [Fact]
    public async Task RerunAfterAnAnsweredApproval_ShouldKeepTheAnswerAndNotAskAgain()
    {
        await InitializeAsync();

        var job = await SeedScheduledJobAsync($"RerunApproval_{Guid.CreateVersion7():N}");
        var approvalId = Guid.CreateVersion7();
        var stepId = Guid.CreateVersion7();

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = $"RerunApproval_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = 3600,
            FailureStrategy = WorkflowFailureStrategy.StopOnFirstFailure,
            Definition = new WorkflowDefinition
            {
                Steps =
                [
                    new WorkflowStepDefinition { Id = approvalId, Key = "ask", StepName = "Ask", NodeType = WorkflowNodeType.Approval, Order = 1, Config = new System.Text.Json.Nodes.JsonObject { ["title"] = "Pay", ["approverRoles"] = new System.Text.Json.Nodes.JsonArray("finance") } },
                    new WorkflowStepDefinition { Id = stepId, Key = "pay", StepName = "Pay", NodeType = WorkflowNodeType.Task, JobId = job.Id, Order = 2 },
                ],
                Edges = [new WorkflowEdgeDefinition { SourceStepId = approvalId, TargetStepId = stepId, SourcePort = "approved", Order = 1 }]
            }
        };

        var dbContext = GetDbContext();
        dbContext.Workflows.Add(workflow);
        await dbContext.SaveChangesAsync();

        var runId = await SeedRunningRunAsync(workflow, (stepId, job, WorkflowStepStatus.Failed, JobOccurrenceStatus.Failed));
        var answeredAt = DateTime.UtcNow.AddMinutes(-3);

        dbContext = GetDbContext();
        var originalRun = await dbContext.WorkflowRuns.AsNoTracking().FirstAsync(r => r.Id == runId);

        dbContext.WorkflowStepRuns.Add(new WorkflowStepRun
        {
            Id = Guid.CreateVersion7(),
            ProjectId = originalRun.ProjectId,
            RunId = runId,
            StepId = approvalId,
            StepKey = "ask",
            NodeType = WorkflowNodeType.Approval,
            Status = WorkflowStepStatus.Completed,
            Port = "approved",
            Input = """{"title":"Pay","approverRoles":["finance"]}""",
            Output = """{"approved":true,"by":"jane"}""",
            StartedAt = answeredAt.AddMinutes(-1),
            EndedAt = answeredAt,
            UpdatedAt = answeredAt,
        });
        await dbContext.SaveChangesAsync();
        await dbContext.WorkflowRuns.Where(r => r.Id == runId).ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, WorkflowStatus.Failed));

        var mediator = _serviceProvider.GetRequiredService<MediatR.IMediator>();
        var rerun = await mediator.Send(new Milvaion.Application.Features.Workflows.RerunWorkflow.RerunWorkflowCommand { RunId = runId, FromStepId = stepId });

        rerun.IsSuccess.Should().BeTrue();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        var engine = CreateWorkflowEngineService();
        await engine.StartAsync(cts.Token);

        var pay = await WaitForStepAsync(rerun.Data.Id, stepId, o => o.StepStatus == WorkflowStepStatus.Running, cts.Token);

        await engine.StopAsync(CancellationToken.None);

        pay.Should().NotBeNull("the approval keeps its answer, so the step after it runs at once");

        var approval = await GetDbContext().WorkflowStepRuns.AsNoTracking().Where(s => s.RunId == rerun.Data.Id && s.StepId == approvalId).ToListAsync(CancellationToken.None);

        approval.Should().ContainSingle();
        approval[0].Status.Should().Be(WorkflowStepStatus.Completed);
        approval[0].Port.Should().Be("approved");
        approval[0].Output.Should().Be("""{"approved":true,"by":"jane"}""");
        approval[0].EndedAt.Should().BeCloseTo(answeredAt, TimeSpan.FromMilliseconds(1));
        approval[0].WakeAt.Should().BeNull();
    }

    [Fact]
    public async Task CompletedStepThatLostItsBinding_ShouldBeRelinkedAndRunShouldContinue()
    {
        await InitializeAsync();

        var job1 = await SeedScheduledJobAsync($"Unbound1_{Guid.CreateVersion7():N}");
        var job2 = await SeedScheduledJobAsync($"Unbound2_{Guid.CreateVersion7():N}");
        var (workflow, step1Id, step2Id) = await SeedTwoStepWorkflowAsync(job1.Id, job2.Id);

        var runId = await SeedRunningRunAsync(workflow,
                                              (null, job1, WorkflowStepStatus.Completed, JobOccurrenceStatus.Completed),
                                              (step2Id, job2, WorkflowStepStatus.Pending, JobOccurrenceStatus.Queued));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var engine = CreateWorkflowEngineService();
        await engine.StartAsync(cts.Token);

        var step2 = await WaitForStepAsync(runId, step2Id, o => o.StepStatus == WorkflowStepStatus.Running, cts.Token);

        await engine.StopAsync(CancellationToken.None);

        step2.Should().NotBeNull("the engine should relink the completed step and dispatch the next one");

        var relinked = await GetDbContext().JobOccurrences.AsNoTracking().FirstAsync(o => o.WorkflowRunId == runId && o.JobId == job1.Id, CancellationToken.None);
        relinked.WorkflowStepId.Should().Be(step1Id);
    }

    [Fact]
    public async Task UnboundStepThatCannotBeMatched_ShouldFailRunInsteadOfBlockingIt()
    {
        await InitializeAsync();

        var job = await SeedScheduledJobAsync($"Ambiguous_{Guid.CreateVersion7():N}");

        // Both steps run the same job, so an unbound occurrence of it cannot be told apart.
        var (workflow, _, _) = await SeedTwoStepWorkflowAsync(job.Id, job.Id);

        var runId = await SeedRunningRunAsync(workflow,
                                              (null, job, WorkflowStepStatus.Completed, JobOccurrenceStatus.Completed),
                                              (null, job, WorkflowStepStatus.Pending, JobOccurrenceStatus.Queued));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var engine = CreateWorkflowEngineService();
        await engine.StartAsync(cts.Token);

        var failed = await WaitForRunAsync(runId, WorkflowStatus.Failed, cts.Token);

        await engine.StopAsync(CancellationToken.None);

        failed.Should().BeTrue();
        (await GetDbContext().WorkflowRuns.AsNoTracking().FirstAsync(r => r.Id == runId)).Error.Should().Contain("not bound to a step");
    }

    /// <summary>
    /// The zombie detector marks a lost occurrence Unknown. Before 1.6.2 it left the step Running, and the run with it.
    /// </summary>
    [Fact]
    public async Task StepWhoseOccurrenceWasMarkedUnknown_ShouldFailRun()
    {
        await InitializeAsync();

        var job1 = await SeedScheduledJobAsync($"Zombie1_{Guid.CreateVersion7():N}");
        var job2 = await SeedScheduledJobAsync($"Zombie2_{Guid.CreateVersion7():N}");
        var (workflow, step1Id, step2Id) = await SeedTwoStepWorkflowAsync(job1.Id, job2.Id);

        var runId = await SeedRunningRunAsync(workflow,
                                              (step1Id, job1, WorkflowStepStatus.Running, JobOccurrenceStatus.Unknown),
                                              (step2Id, job2, WorkflowStepStatus.Pending, JobOccurrenceStatus.Queued));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var engine = CreateWorkflowEngineService();
        await engine.StartAsync(cts.Token);

        var failed = await WaitForRunAsync(runId, WorkflowStatus.Failed, cts.Token);

        await engine.StopAsync(CancellationToken.None);

        failed.Should().BeTrue("a step whose occurrence ended Unknown has failed");

        var db = GetDbContext();
        (await db.JobOccurrences.AsNoTracking().FirstAsync(o => o.WorkflowRunId == runId && o.WorkflowStepId == step1Id)).StepStatus.Should().Be(WorkflowStepStatus.Failed);
        (await db.JobOccurrences.AsNoTracking().FirstAsync(o => o.WorkflowRunId == runId && o.WorkflowStepId == step2Id)).StepStatus.Should().Be(WorkflowStepStatus.Skipped);
    }

    [Fact]
    public async Task RunWaitingOnACancelledStep_ShouldFailInsteadOfStayingRunning()
    {
        await InitializeAsync();

        var job1 = await SeedScheduledJobAsync($"Deadlock1_{Guid.CreateVersion7():N}");
        var job2 = await SeedScheduledJobAsync($"Deadlock2_{Guid.CreateVersion7():N}");
        var (workflow, step1Id, step2Id) = await SeedTwoStepWorkflowAsync(job1.Id, job2.Id);

        // The first step's occurrence was cancelled on its own (not through the run), so the second can never start.
        var runId = await SeedRunningRunAsync(workflow,
                                              (step1Id, job1, WorkflowStepStatus.Cancelled, JobOccurrenceStatus.Cancelled),
                                              (step2Id, job2, WorkflowStepStatus.Pending, JobOccurrenceStatus.Queued));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var engine = CreateWorkflowEngineService();
        await engine.StartAsync(cts.Token);

        var failed = await WaitForRunAsync(runId, WorkflowStatus.Failed, cts.Token);

        await engine.StopAsync(CancellationToken.None);

        failed.Should().BeTrue();
        (await GetDbContext().WorkflowRuns.AsNoTracking().FirstAsync(r => r.Id == runId)).Error.Should().Contain("No step can run");
    }

    [Fact]
    public async Task RunOfAnOlderVersion_ShouldUseThatVersionsSteps()
    {
        await InitializeAsync();

        var oldJob = await SeedScheduledJobAsync($"OldVersion_{Guid.CreateVersion7():N}");
        var newJob = await SeedScheduledJobAsync($"NewVersion_{Guid.CreateVersion7():N}");

        var oldStepId = Guid.CreateVersion7();
        var newStepId = Guid.CreateVersion7();

        // Version 2 replaced the only step; the run was triggered on version 1.
        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = $"Versioned_{Guid.CreateVersion7():N}",
            IsActive = true,
            Version = 2,
            FailureStrategy = WorkflowFailureStrategy.StopOnFirstFailure,
            Definition = new WorkflowDefinition
            {
                Steps = [new WorkflowStepDefinition { Id = newStepId, StepName = "New", NodeType = WorkflowNodeType.Task, JobId = newJob.Id, Order = 1 }],
                Edges = []
            },
            Versions =
            [
                new WorkflowSnapshot
                {
                    Version = 1,
                    Steps = [new WorkflowStepSnapshot { Id = oldStepId, StepName = "Old", NodeType = WorkflowNodeType.Task, JobId = oldJob.Id, Order = 1 }],
                    Edges = []
                }
            ]
        };

        var dbContext = GetDbContext();
        dbContext.Workflows.Add(workflow);
        await dbContext.SaveChangesAsync();

        var runId = await SeedRunningRunAsync(workflow, workflowVersion: 1, (oldStepId, oldJob, WorkflowStepStatus.Pending, JobOccurrenceStatus.Queued));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var engine = CreateWorkflowEngineService();
        await engine.StartAsync(cts.Token);

        var dispatched = await WaitForStepAsync(runId, oldStepId, o => o.StepStatus == WorkflowStepStatus.Running, cts.Token);

        await engine.StopAsync(CancellationToken.None);

        dispatched.Should().NotBeNull("the step of the run's own version should be dispatched");
    }

    /// <summary>
    /// A cron workflow that is far behind fires once for the newest slot, and the slot is stored before the run is
    /// triggered, so the next passes do not trigger it again.
    /// </summary>
    [Fact]
    public async Task CronWorkflowBehindSchedule_ShouldTriggerOnceAndStoreTheSlot()
    {
        await InitializeAsync();

        var job = await SeedScheduledJobAsync($"Cron_{Guid.CreateVersion7():N}");

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = $"HourlyCron_{Guid.CreateVersion7():N}",
            IsActive = true,
            CronExpression = "0 0 * * * *",
            LastScheduledRunAt = DateTime.UtcNow.AddHours(-5),
            FailureStrategy = WorkflowFailureStrategy.StopOnFirstFailure,
            Definition = new WorkflowDefinition
            {
                Steps = [new WorkflowStepDefinition { Id = Guid.CreateVersion7(), StepName = "Hourly", NodeType = WorkflowNodeType.Task, JobId = job.Id, Order = 1 }],
                Edges = []
            }
        };

        var dbContext = GetDbContext();
        dbContext.Workflows.Add(workflow);
        await dbContext.SaveChangesAsync();

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var engine = CreateWorkflowEngineService();
        await engine.StartAsync(cts.Token);

        // Several passes at one second each.
        await Task.Delay(TimeSpan.FromSeconds(5), cts.Token);

        await engine.StopAsync(CancellationToken.None);

        var db = GetDbContext();
        (await db.WorkflowRuns.AsNoTracking().CountAsync(r => r.WorkflowId == workflow.Id)).Should().Be(1);

        var now = DateTime.UtcNow;
        var expectedSlot = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0, DateTimeKind.Utc);
        (await db.Workflows.AsNoTracking().FirstAsync(w => w.Id == workflow.Id)).LastScheduledRunAt.Should().Be(expectedSlot);
    }

    #region Helpers

    private async Task<(Workflow Workflow, Guid Step1Id, Guid Step2Id)> SeedTwoStepWorkflowAsync(Guid job1Id, Guid job2Id)
    {
        var step1Id = Guid.CreateVersion7();
        var step2Id = Guid.CreateVersion7();

        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = $"TwoStep_{Guid.CreateVersion7():N}",
            IsActive = true,
            TimeoutSeconds = 3600,
            FailureStrategy = WorkflowFailureStrategy.StopOnFirstFailure,
            Definition = new WorkflowDefinition
            {
                Steps =
                [
                    new WorkflowStepDefinition { Id = step1Id, StepName = "First", NodeType = WorkflowNodeType.Task, JobId = job1Id, Order = 1 },
                    new WorkflowStepDefinition { Id = step2Id, StepName = "Second", NodeType = WorkflowNodeType.Task, JobId = job2Id, Order = 2 },
                ],
                Edges = [new WorkflowEdgeDefinition { SourceStepId = step1Id, TargetStepId = step2Id, Order = 1 }]
            }
        };

        var dbContext = GetDbContext();
        dbContext.Workflows.Add(workflow);
        await dbContext.SaveChangesAsync();

        return (workflow, step1Id, step2Id);
    }

    private Task<Guid> SeedRunningRunAsync(Workflow workflow, params (Guid? StepId, ScheduledJob Job, WorkflowStepStatus StepStatus, JobOccurrenceStatus Status)[] steps)
        => SeedRunningRunAsync(workflow, workflow.Version, steps);

    private async Task<Guid> SeedRunningRunAsync(Workflow workflow, int workflowVersion, params (Guid? StepId, ScheduledJob Job, WorkflowStepStatus StepStatus, JobOccurrenceStatus Status)[] steps)
    {
        var now = DateTime.UtcNow;
        var runId = Guid.CreateVersion7();

        var dbContext = GetDbContext();

        dbContext.WorkflowRuns.Add(new WorkflowRun
        {
            Id = runId,
            WorkflowId = workflow.Id,
            WorkflowVersion = workflowVersion,
            Status = WorkflowStatus.Running,
            TriggerReason = "Recovery test",
            StartTime = now.AddSeconds(-5),
        });

        foreach (var (stepId, job, stepStatus, status) in steps)
        {
            dbContext.JobOccurrences.Add(new JobOccurrence
            {
                Id = Guid.CreateVersion7(),
                WorkflowRunId = runId,
                WorkflowStepId = stepId,
                JobId = job.Id,
                JobName = job.JobNameInWorker,
                StepStatus = stepStatus,
                Status = status,
                CreatedAt = now,
                EndTime = status is JobOccurrenceStatus.Queued or JobOccurrenceStatus.Running ? null : now,
            });
        }

        await dbContext.SaveChangesAsync();

        return runId;
    }

    private async Task<JobOccurrence> WaitForStepAsync(Guid runId, Guid stepId, Func<JobOccurrence, bool> predicate, CancellationToken cancellationToken)
    {
        JobOccurrence found = null;

        await WaitForConditionAsync(async () =>
        {
            var occ = await GetDbContext().JobOccurrences.AsNoTracking().FirstOrDefaultAsync(o => o.WorkflowRunId == runId && o.WorkflowStepId == stepId, cancellationToken);

            if (occ != null && predicate(occ))
                found = occ;

            return found != null;
        }, timeout: TimeSpan.FromSeconds(20), pollInterval: TimeSpan.FromMilliseconds(300), cancellationToken: cancellationToken);

        return found;
    }

    private Task<bool> WaitForRunAsync(Guid runId, WorkflowStatus status, CancellationToken cancellationToken)
        => WaitForConditionAsync(async () => (await GetDbContext().WorkflowRuns.AsNoTracking().FirstOrDefaultAsync(r => r.Id == runId, cancellationToken))?.Status == status,
                                 timeout: TimeSpan.FromSeconds(20),
                                 pollInterval: TimeSpan.FromMilliseconds(300),
                                 cancellationToken: cancellationToken);

    private WorkflowEngineService CreateWorkflowEngineService() => new(_serviceProvider,
                                                                       Options.Create(new WorkflowEngineOptions { Enabled = true, PollingIntervalSeconds = 1, SweepIntervalSeconds = 1 }),
                                                                       _serviceProvider.GetRequiredService<ILoggerFactory>(),
                                                                       null);

    private StatusTrackerService CreateStatusTrackerService() => new(_serviceProvider,
                                                                     _serviceProvider.GetRequiredService<ISchedulerStore>(),
                                                                     _serviceProvider.GetRequiredService<IStatsStore>(),
                                                                     _serviceProvider.GetRequiredService<IAlertNotifier>(),
                                                                     _serviceProvider.GetRequiredService<IMessageConsumerTransport>(),
                                                                     Options.Create(new StatusTrackerOptions { Enabled = true, BatchSize = 10, BatchIntervalMs = 300 }),
                                                                     Options.Create(new JobAutoDisableOptions { Enabled = false }),
                                                                     _serviceProvider.GetRequiredService<ILoggerFactory>(),
                                                                     _serviceProvider.GetRequiredService<BackgroundServiceMetrics>());

    private async Task ReportAsync(JobOccurrence occurrence, JobOccurrenceStatus status, CancellationToken cancellationToken, string result = null)
    {
        var now = DateTime.UtcNow;

        var message = new JobStatusUpdateMessage
        {
            OccurrenceId = occurrence.Id,
            JobId = occurrence.JobId,
            WorkerId = "e2e-worker",
            InstanceId = "e2e-worker-1",
            Status = status,
            StartTime = status == JobOccurrenceStatus.Running ? now : null,
            EndTime = status == JobOccurrenceStatus.Running ? null : now,
            DurationMs = status == JobOccurrenceStatus.Running ? null : 10,
            Result = result,
        };

        var connectionFactory = new ConnectionFactory
        {
            HostName = _factory.GetRabbitMqHost(),
            Port = _factory.GetRabbitMqPort(),
            UserName = "guest",
            Password = "guest"
        };

        await using var connection = await connectionFactory.CreateConnectionAsync(cancellationToken);
        await using var channel = await connection.CreateChannelAsync(cancellationToken: cancellationToken);

        await channel.QueueDeclareAsync(queue: WorkerConstant.Queues.StatusUpdates, durable: true, exclusive: false, autoDelete: false, arguments: null, cancellationToken: cancellationToken);

        var body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message, ConstantJsonOptions.PropNameCaseInsensitive));

        await channel.BasicPublishAsync(exchange: "", routingKey: WorkerConstant.Queues.StatusUpdates, mandatory: false, basicProperties: new BasicProperties { Persistent = true }, body: body, cancellationToken: cancellationToken);

        // Running and Completed of one occurrence in one batch is applied in order, but give the tracker a beat.
        await Task.Delay(500, cancellationToken);
    }

    #endregion
}
