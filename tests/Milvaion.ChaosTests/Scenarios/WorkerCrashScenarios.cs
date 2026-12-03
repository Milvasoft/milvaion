using FluentAssertions;
using Milvaion.ChaosTests.Infrastructure;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Xunit.Abstractions;

namespace Milvaion.ChaosTests.Scenarios;

/// <summary>
/// A worker process dies in the middle of a job.
/// </summary>
public abstract class WorkerCrashScenarios(ChaosStack stack, ITestOutputHelper output) : ChaosTestBase(stack, output)
{
    [Fact]
    public async Task WorkerKilledMidJob_JobIsRedeliveredAndRunsOnceMore()
    {
        var workerId = NewWorkerId();
        var first = await Stack.StartWorkerAsync(workerId);

        var jobId = await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 8000, tickMs = 250 });
        var occurrenceId = await Api.TriggerAsync(jobId);

        // Kill it once the body has run for a while and its logs have reached the API.
        await WaitForLedgerStartsAsync(occurrenceId, 1);
        await Wait.UntilAsync(async () => (await Db.LogsAsync(occurrenceId)).Any(l => l.Message == "tick 3"), Outcome, () => "the first attempt's logs to arrive");

        var firstPid = first.Id;
        var killedAt = DateTime.UtcNow;

        Stack.KillWorker(first);

        // Another instance of the same worker takes over: RabbitMQ requeues the unacknowledged message when the
        // connection drops; the gateway hands the job out again when its lease expires.
        await Stack.StartWorkerAsync(workerId);

        var occurrence = await WaitForStatusAsync(occurrenceId, JobOccurrenceStatus.Completed);

        var entries = Ledger.Of(occurrenceId);

        entries.Count(e => e.IsStart).Should().Be(2, "the killed attempt plus exactly one redelivery");
        entries.Count(e => e.IsFinish).Should().Be(1);
        entries.Where(e => e.IsStart).Last().At.Should().BeAfter(killedAt, "the second attempt may only start after the first one died");
        AssertEachBodyFinishedExactlyOnce([occurrence]);

        var logs = await WaitForLogsAsync(occurrenceId, l => l.Any(x => x.Message == "chaos body finished"), "the last log line of the second attempt");

        logs.Should().Contain(l => l.Message == $"chaos body started in process {firstPid}", "the killed attempt's logs are kept");
        logs.Should().Contain(l => l.Category == "Redelivery", "the second attempt is recorded as a redelivery");
        logs.Should().Contain(l => l.Message == "chaos body finished");
    }

    [Fact]
    public async Task WorkerKilledAndNotReplaced_ZombieDetectorFailsTheOccurrence_ThenANewWorkerFinishesIt()
    {
        var workerId = NewWorkerId();
        var worker = await Stack.StartWorkerAsync(workerId);

        // One minute without a heartbeat makes the occurrence a zombie.
        var jobId = await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 6000, tickMs = 250 }, zombieTimeoutMinutes: 1);
        var occurrenceId = await Api.TriggerAsync(jobId);

        await WaitForLedgerStartsAsync(occurrenceId, 1);
        await WaitForStatusAsync(occurrenceId, JobOccurrenceStatus.Running);

        Stack.KillWorker(worker);

        var zombie = await WaitForStatusAsync(occurrenceId, JobOccurrenceStatus.Unknown);

        zombie.Exception.Should().Contain("heartbeat", "the detector says why it gave up on the occurrence");
        await WaitForLogsAsync(occurrenceId, l => l.Any(x => x.Category == "ZombieDetector"), "the zombie detector's log line");

        // The message itself was never acknowledged, so a worker that comes back still finishes the job, once.
        await Stack.StartWorkerAsync(workerId);

        var occurrence = await WaitForStatusAsync(occurrenceId, JobOccurrenceStatus.Completed);

        Ledger.Starts(occurrenceId).Should().Be(2);
        AssertEachBodyFinishedExactlyOnce([occurrence]);
    }
}

[Collection(RabbitRedisCollection.Name)]
public sealed class WorkerCrash_RabbitRedis(RabbitRedisStack stack, ITestOutputHelper output) : WorkerCrashScenarios(stack, output);

[Collection(PostgresOnlyCollection.Name)]
public sealed class WorkerCrash_PostgresOnly(PostgresOnlyStack stack, ITestOutputHelper output) : WorkerCrashScenarios(stack, output);
