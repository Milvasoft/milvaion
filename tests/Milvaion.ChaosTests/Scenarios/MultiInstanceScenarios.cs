using FluentAssertions;
using Milvaion.ChaosTests.Infrastructure;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Xunit.Abstractions;

namespace Milvaion.ChaosTests.Scenarios;

/// <summary>
/// Several API instances share one installation. Every instance runs the dispatcher; each due job must still be
/// dispatched once.
/// </summary>
public abstract class MultiInstanceScenarios(ChaosStack stack, ITestOutputHelper output) : ChaosTestBase(stack, output)
{
    [Fact]
    public async Task ThreeApiInstances_DispatchEachDueJobExactlyOnce()
    {
        var workerId = NewWorkerId();

        await Stack.StartWorkerAsync(workerId, new Dictionary<string, string> { ["Worker__MaxParallelJobs"] = "64", ["JobConsumers__ChaosJob__MaxParallelJobs"] = "64" });

        await Task.WhenAll(Stack.StartApiAsync(1), Stack.StartApiAsync(2));

        const int count = 300;
        var due = DateTime.UtcNow.AddSeconds(40);
        var jobs = await CreateManyAsync(count, i => Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 200, tickMs = 100 }, executeAt: due));

        // A recurring job too, every five seconds for as long as the test runs.
        var recurring = await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 100, tickMs = 100 }, cron: "*/5 * * * * *", executeAt: DateTime.UtcNow.AddSeconds(5), concurrentExecutionPolicy: 1);

        var occurrences = await WaitForAllFinalAsync(jobs, count);

        occurrences.Should().HaveCount(count, "three dispatchers polled the same due jobs and each job still ran once");
        occurrences.GroupBy(o => o.JobId).Where(g => g.Count() > 1).Select(g => g.Key).Should().BeEmpty();
        occurrences.Should().OnlyContain(o => o.State == JobOccurrenceStatus.Completed);

        AssertEachBodyFinishedExactlyOnce(occurrences);

        // Each five-second slot of the recurring job fired at most once.
        var runs = (await Db.OccurrencesOfJobsAsync([recurring])).OrderBy(o => o.CreatedAt).ToList();

        await Api.DeleteJobAsync(recurring);

        Output.WriteLine($"Recurring job: {runs.Count} runs");

        runs.Should().NotBeEmpty();
        runs.Zip(runs.Skip(1)).Should().OnlyContain(p => (p.Second.CreatedAt - p.First.CreatedAt) > TimeSpan.FromSeconds(2.5), "two instances must not both fire the same slot");
    }

    /// <summary>
    /// Creates jobs over the API, a few at a time.
    /// </summary>
    protected static async Task<List<Guid>> CreateManyAsync(int count, Func<int, Task<Guid>> create, int parallelism = 8)
    {
        var ids = new Guid[count];

        await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions { MaxDegreeOfParallelism = parallelism }, async (i, _) => ids[i] = await create(i));

        return [.. ids];
    }
}

[Collection(RabbitRedisCollection.Name)]
public sealed class MultiInstance_RabbitRedis(RabbitRedisStack stack, ITestOutputHelper output) : MultiInstanceScenarios(stack, output);

[Collection(PostgresOnlyCollection.Name)]
public sealed class MultiInstance_PostgresOnly(PostgresOnlyStack stack, ITestOutputHelper output) : MultiInstanceScenarios(stack, output);
