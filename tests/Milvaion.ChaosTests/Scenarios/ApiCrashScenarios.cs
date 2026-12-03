using FluentAssertions;
using Milvaion.ChaosTests.Infrastructure;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Xunit.Abstractions;

namespace Milvaion.ChaosTests.Scenarios;

/// <summary>
/// The API process dies while jobs are queued, running and about to become due, and comes back.
/// </summary>
public abstract class ApiCrashScenarios(ChaosStack stack, ITestOutputHelper output) : ChaosTestBase(stack, output)
{
    [Fact]
    public async Task ApiKilledWithJobsQueuedRunningAndDue_EverythingRunsExactlyOnceAfterRestart()
    {
        var workerId = NewWorkerId();

        // Four slots for twelve jobs: when the API dies some run, some wait in the queue.
        await Stack.StartWorkerAsync(workerId, new Dictionary<string, string>
        {
            ["Worker__MaxParallelJobs"] = "4",
            ["JobConsumers__ChaosJob__MaxParallelJobs"] = "4",
        });

        var firstDue = DateTime.UtcNow.AddSeconds(15);
        var early = new List<Guid>();

        for (var i = 0; i < 12; i++)
        {
            // Some of them outlive the API's downtime.
            early.Add(await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = i % 3 == 0 ? 25000 : 5000, tickMs = 500 }, executeAt: firstDue));
        }

        // Due while the API is down.
        var late = new List<Guid>();
        var lateDue = firstDue.AddSeconds(25);

        for (var i = 0; i < 6; i++)
            late.Add(await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 3000, tickMs = 500 }, executeAt: lateDue));

        // Kill the API once the first batch is under way.
        await Wait.UntilAsync(async () => (await Db.OccurrencesOfJobsAsync(early)).Count(o => o.State == JobOccurrenceStatus.Running) >= 3, Outcome, () => "the first jobs to run");

        Stack.KillApi(0);
        Output.WriteLine($"API killed at {DateTime.UtcNow:O}");

        // Stay down past the due time of the second batch.
        var downUntil = lateDue.AddSeconds(5);

        if (downUntil > DateTime.UtcNow)
            await Task.Delay(downUntil - DateTime.UtcNow);

        await Stack.StartApiAsync(0);
        Output.WriteLine($"API back at {DateTime.UtcNow:O}");

        var all = early.Concat(late).ToList();
        var occurrences = await WaitForAllFinalAsync(all, all.Count);

        occurrences.Should().HaveCount(all.Count, "every due job is dispatched exactly once, also when it fell due while the API was down");
        occurrences.GroupBy(o => o.JobId).Should().OnlyContain(g => g.Count() == 1);
        occurrences.Should().OnlyContain(o => o.State == JobOccurrenceStatus.Completed, "the statuses sent while the API was down are not lost");

        AssertEachBodyFinishedExactlyOnce(occurrences);

        foreach (var occurrence in occurrences)
            await WaitForLogsAsync(occurrence.Id, logs => logs.Any(l => l.Message == "chaos body finished"), "the last log line written by the body");
    }
}

[Collection(RabbitRedisCollection.Name)]
public sealed class ApiCrash_RabbitRedis(RabbitRedisStack stack, ITestOutputHelper output) : ApiCrashScenarios(stack, output);

[Collection(PostgresOnlyCollection.Name)]
public sealed class ApiCrash_PostgresOnly(PostgresOnlyStack stack, ITestOutputHelper output) : ApiCrashScenarios(stack, output);
