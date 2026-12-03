using FluentAssertions;
using Milvaion.ChaosTests.Infrastructure;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Xunit.Abstractions;

namespace Milvaion.ChaosTests.Scenarios;

/// <summary>
/// A gateway worker is cut off for longer than a lease while another instance of the same worker is up. Only the worker
/// gateway has leases, so this runs in the PostgreSQL-only topology.
/// </summary>
public abstract class LeaseTakeoverScenarios(ChaosStack stack, ITestOutputHelper output) : ChaosTestBase(stack, output)
{
    // MilvaionConfig:PostgresTransport:LeaseSeconds of the suite's API.
    private static readonly TimeSpan _lease = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task WorkerCutOffPastItsLease_AnotherInstanceTakesOver_AndTheFirstIsFenced()
    {
        var workerId = NewWorkerId();
        var first = await Stack.StartWorkerAsync(workerId);

        var jobId = await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 25000, tickMs = 250 });
        var occurrenceId = await Api.TriggerAsync(jobId);

        await WaitForLedgerStartsAsync(occurrenceId, 1);
        await WaitForStatusAsync(occurrenceId, JobOccurrenceStatus.Running);

        // Frozen, the first instance renews nothing and reaches nobody, but keeps its run.
        first.Suspend();

        try
        {
            var second = await Stack.StartWorkerAsync(workerId);

            // Its lease expires and the second instance takes the job.
            await WaitForLedgerStartsAsync(occurrenceId, 2);

            var resumedAt = DateTime.UtcNow;

            first.Resume();

            // Its first renewal after it is back says the lease is gone; renewals go out every third of a lease.
            await first.WaitForLineAsync(l => l.Contains("Lost the lease of job message", StringComparison.Ordinal), _lease / 3 + TimeSpan.FromSeconds(10),
                                         "the first instance to learn that it lost the lease");

            Output.WriteLine($"The first instance learned of the takeover {(DateTime.UtcNow - resumedAt).TotalSeconds:F1}s after it was resumed");

            var occurrence = await WaitForStatusAsync(occurrenceId, JobOccurrenceStatus.Completed);

            // Long enough for anything the first instance kept through the freeze to arrive and be refused.
            await Task.Delay(TimeSpan.FromSeconds(5));

            var entries = Ledger.Of(occurrenceId);

            entries.Count(e => e.IsStart).Should().Be(2);
            entries.Where(e => e.IsFinish).Should().ContainSingle("the first run is cancelled when it learns it lost the lease")
                   .Which.ProcessId.Should().Be(second.Id);

            var final = await Db.OccurrenceAsync(occurrenceId);

            final.State.Should().Be(JobOccurrenceStatus.Completed, "the fenced instance's cancellation is refused");
            occurrence.State.Should().Be(JobOccurrenceStatus.Completed);
        }
        finally
        {
            if (!first.HasExited)
                first.Resume();
        }
    }
}

[Collection(PostgresOnlyCollection.Name)]
public sealed class LeaseTakeover_PostgresOnly(PostgresOnlyStack stack, ITestOutputHelper output) : LeaseTakeoverScenarios(stack, output);
