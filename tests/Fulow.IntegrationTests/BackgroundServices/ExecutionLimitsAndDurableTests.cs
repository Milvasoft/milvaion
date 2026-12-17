using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Fulow.Application.Utils.Models.Options;
using Fulow.Domain;
using Fulow.Domain.Enums;
using Fulow.Infrastructure.BackgroundServices;
using Fulow.Application.Execution;
using Fulow.Infrastructure.Services.Execution;
using Fulow.IntegrationTests.TestBase;
using Milvasoft.Fulow.Sdk.Domain;
using Milvasoft.Fulow.Sdk.Domain.Enums;
using Milvasoft.Fulow.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Fulow.IntegrationTests.BackgroundServices;

/// <summary>
/// The execution gate and durable execution against a real PostgreSQL: they run their transactions through the
/// retrying execution strategy, which refuses a transaction started outside it.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class ExecutionLimitsAndDurableTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    [Fact]
    public async Task Gate_WithAConcurrencyKey_ShouldAdmitTheFirstRun_AndSkipTheSecond()
    {
        await InitializeAsync();

        var job = await SeedScheduledJobAsync("GateJob");
        job.ConcurrencyKey = "tenant-a";
        job.MaxConcurrentRuns = 1;
        job.ConcurrentExecutionPolicy = ConcurrentExecutionPolicy.Skip;

        var first = await SeedJobOccurrenceAsync(job.Id, "GateJob");
        var second = await SeedJobOccurrenceAsync(job.Id, "GateJob");

        await using var scope = _factory.Services.CreateAsyncScope();
        var gate = scope.ServiceProvider.GetRequiredService<IExecutionGate>();

        (await gate.EnterAsync(job, first.Id, false, CancellationToken.None)).Verdict.Should().Be(GateVerdict.Admit);

        var db = GetDbContext();
        await db.JobOccurrences.IgnoreQueryFilters().Where(o => o.Id == first.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, JobOccurrenceStatus.Running));

        (await gate.EnterAsync(job, second.Id, false, CancellationToken.None)).Verdict.Should().Be(GateVerdict.Skip);
        (await GetOccurrenceAsync(second.Id)).Status.Should().Be(JobOccurrenceStatus.Skipped);
    }

    [Fact]
    public async Task Gate_WithAFullRateLimit_ShouldStoreTheHold_SoTheRunIsReleasedLater()
    {
        await InitializeAsync();

        var job = await SeedScheduledJobAsync("RateJob");
        var limitName = $"job-api-{Guid.NewGuid():N}"[..28];
        var db = GetDbContext();
        db.RateLimits.Add(new RateLimit { Id = Guid.CreateVersion7(), ProjectId = job.ProjectId, Name = limitName, Limit = 1, Window = RateLimitWindow.Day });
        await db.SaveChangesAsync();
        _serviceProvider.GetRequiredService<IRateLimitSpender>().Invalidate(job.ProjectId);

        job.RateLimits = [new RateLimitUse { Name = limitName }];
        var first = await SeedJobOccurrenceAsync(job.Id, "RateJob");
        var second = await SeedJobOccurrenceAsync(job.Id, "RateJob");
        var gate = _serviceProvider.GetRequiredService<IExecutionGate>();

        (await gate.EnterAsync(job, first.Id, false, CancellationToken.None)).Verdict.Should().Be(GateVerdict.Admit);
        (await gate.EnterAsync(job, second.Id, false, CancellationToken.None)).Verdict.Should().Be(GateVerdict.Hold);

        var held = await GetOccurrenceAsync(second.Id);
        held.Status.Should().Be(JobOccurrenceStatus.Queued);
        held.HoldReason.Should().Contain(limitName);
        (await GetDbContext().HeldDispatches.IgnoreQueryFilters().AsNoTracking().AnyAsync(h => h.OccurrenceId == second.Id)).Should().BeTrue("the release service sends it when the window frees");
    }

    [Fact]
    public async Task StepRateLimit_ShouldSendTheFirstStep_AndKeepTheSecondQueued_UntilTheWindowFrees()
    {
        await InitializeAsync();

        var job = await SeedScheduledJobAsync("StepLimitJob");
        var limitName = $"step-api-{Guid.NewGuid():N}"[..30];
        var uses = new List<RateLimitUse> { new() { Name = limitName } };

        // Two steps side by side, both spending from a limit of one unit a day.
        var first = new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "first", StepName = "First", NodeType = WorkflowNodeType.Task, JobId = job.Id, Order = 1, RateLimits = uses };
        var second = new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "second", StepName = "Second", NodeType = WorkflowNodeType.Task, JobId = job.Id, Order = 2, RateLimits = uses };
        var workflow = new Workflow
        {
            Id = Guid.CreateVersion7(),
            Name = "Step rate limit",
            IsActive = true,
            Definition = new WorkflowDefinition { Steps = [first, second], Edges = [] },
        };

        var db = GetDbContext();
        db.Workflows.Add(workflow);
        await db.SaveChangesAsync();

        db.RateLimits.Add(new RateLimit { Id = Guid.CreateVersion7(), ProjectId = workflow.ProjectId, Name = limitName, Limit = 1, Window = RateLimitWindow.Day });
        await db.SaveChangesAsync();

        // As saving a limit does: the gate reads the limits of the project again.
        _serviceProvider.GetRequiredService<IRateLimitSpender>().Invalidate(workflow.ProjectId);

        var trigger = await _serviceProvider.GetRequiredService<MediatR.IMediator>().Send(new Fulow.Application.Features.Workflows.TriggerWorkflow.TriggerWorkflowCommand { WorkflowId = workflow.Id, Reason = "Test run" });
        var runId = trigger.Data.Id;

        var engine = new WorkflowEngineService(_serviceProvider,
                                               Options.Create(new WorkflowEngineOptions { Enabled = true, PollingIntervalSeconds = 1, SweepIntervalSeconds = 1 }),
                                               _serviceProvider.GetRequiredService<ILoggerFactory>(),
                                               null);

        await engine.StartAsync(CancellationToken.None);

        List<JobOccurrence> occurrences = [];

        try
        {
            var dispatched = await WaitForConditionAsync(async () =>
            {
                occurrences = await GetDbContext().JobOccurrences.IgnoreQueryFilters().AsNoTracking().Where(o => o.WorkflowRunId == runId).ToListAsync();

                return occurrences.Count == 2 && occurrences.Count(o => o.HoldReason == null && o.Status == JobOccurrenceStatus.Queued) == 1 && occurrences.Count(o => o.HoldReason != null) == 1;
            }, timeout: TimeSpan.FromSeconds(30), pollInterval: TimeSpan.FromMilliseconds(250));

            dispatched.Should().BeTrue("one step spends the only unit of the day and goes, the other waits for the window ({0})",
                                       string.Join("; ", occurrences.Select(o => $"{o.Status}/{o.StepStatus}/{o.HoldReason}/{o.Exception}")));
        }
        finally
        {
            await engine.StopAsync(CancellationToken.None);
            engine.Dispose();
        }

        var held = occurrences.Single(o => o.HoldReason != null);
        held.Status.Should().Be(JobOccurrenceStatus.Queued);
        held.StepStatus.Should().Be(WorkflowStepStatus.Running, "the engine counts the step as sent; the gate holds it");
        held.HoldReason.Should().Contain(limitName);

        var waiting = await GetDbContext().HeldDispatches.IgnoreQueryFilters().AsNoTracking().SingleAsync(h => h.OccurrenceId == held.Id);
        waiting.ReleaseAfter.Should().BeAfter(DateTime.UtcNow.AddMinutes(-1), "it is released when the day window ends");
        waiting.Job.Should().Contain(limitName, "the released step spends from the step's limit again");
    }

    [Fact]
    public async Task Durable_SuspendedWait_ShouldTakeAnEvent_AndBeDueForResume()
    {
        await InitializeAsync();

        var job = await SeedScheduledJobAsync("DurableJob");
        var occurrence = await SeedJobOccurrenceAsync(job.Id, "DurableJob", JobOccurrenceStatus.Running);
        var projectId = (await GetOccurrenceAsync(occurrence.Id)).ProjectId;
        var now = DateTime.UtcNow;

        await using var scope = _factory.Services.CreateAsyncScope();
        var durable = scope.ServiceProvider.GetRequiredService<IDurableExecution>();

        var suspend = new JobStatusUpdateMessage
        {
            OccurrenceId = occurrence.Id,
            JobId = job.Id,
            Status = JobOccurrenceStatus.Suspended,
            Resume = 0,
            Durable = new DurableReport
            {
                Checkpoints =
                [
                    new DurableCheckpoint { Seq = 0, Kind = DurableCheckpointKind.Step, Name = "charge", Result = "1", Done = true, CreatedAt = now, DoneAt = now },
                    new DurableCheckpoint { Seq = 1, Kind = DurableCheckpointKind.Event, Name = "order.paid", Correlation = "o-1", Until = now.AddHours(1), CreatedAt = now },
                ],
                SuspendUntil = now.AddHours(1),
                WaitSeq = 1,
                Job = new JsonObject { ["Id"] = job.Id.ToString(), ["JobNameInWorker"] = "DurableJob" },
            },
        };

        (await durable.RecordAsync([suspend], CancellationToken.None)).Should().BeEmpty();

        var db = GetDbContext();
        await db.JobOccurrences.IgnoreQueryFilters().Where(o => o.Id == occurrence.Id).ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, JobOccurrenceStatus.Suspended));

        (await durable.DeliverEventAsync(projectId, "order.paid", "o-2", "{}", CancellationToken.None)).Should().Be(0, "another order");
        (await durable.DeliverEventAsync(projectId, "order.paid", "o-1", "{\"amount\":50}", CancellationToken.None)).Should().Be(1);
        (await durable.DeliverEventAsync(projectId, "order.paid", "o-1", "{}", CancellationToken.None)).Should().Be(0, "an event is taken once");

        var state = await db.DurableStates.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.OccurrenceId == occurrence.Id);
        state.SuspendedUntil.Should().NotBeNull().And.BeOnOrBefore(DateTime.UtcNow);

        // Resuming publishes again; whether or not the broker takes it, the pass runs its transaction without error.
        await durable.ResumeDueAsync(10, CancellationToken.None);

        var timeline = await durable.GetTimelineAsync(occurrence.Id, CancellationToken.None);
        timeline.Checkpoints.Should().Contain(c => c.Seq == 1 && c.Done && c.Result.Contains("50"));
    }
}
