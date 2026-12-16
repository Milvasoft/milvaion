using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Execution;
using Milvaion.Infrastructure.Services.Execution;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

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
