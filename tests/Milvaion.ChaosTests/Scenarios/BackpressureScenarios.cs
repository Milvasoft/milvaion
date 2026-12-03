using FluentAssertions;
using Milvaion.ChaosTests.Infrastructure;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.Diagnostics;
using Xunit.Abstractions;

namespace Milvaion.ChaosTests.Scenarios;

/// <summary>
/// Thousands of jobs fall due in the same second.
/// </summary>
public abstract class BackpressureScenarios(ChaosStack stack, ITestOutputHelper output) : ChaosTestBase(stack, output)
{
    /// <summary>
    /// Size of the burst. <c>CHAOS_BURST_SIZE</c> overrides it.
    /// </summary>
    private static int BurstSize => int.TryParse(Environment.GetEnvironmentVariable("CHAOS_BURST_SIZE"), out var size) && size > 0 ? size : 2000;

    [Fact]
    public async Task BurstOfDueJobs_IsDrainedWithoutLossOrDuplicates()
    {
        var workerId = NewWorkerId();
        var settings = new Dictionary<string, string> { ["Worker__MaxParallelJobs"] = "64", ["JobConsumers__ChaosJob__MaxParallelJobs"] = "64" };

        // Two instances of the worker share the queue.
        await Stack.StartWorkerAsync(workerId, settings);
        await Stack.StartWorkerAsync(workerId, settings);

        var count = BurstSize;

        // Long enough ahead that every job exists before the first falls due.
        var due = DateTime.UtcNow.AddSeconds(30 + count / 40);
        var create = Stopwatch.StartNew();
        var jobs = await CreateManyAsync(count, _ => Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 100, tickMs = 100 }, executeAt: due));

        Output.WriteLine($"Created {count} jobs in {create.Elapsed.TotalSeconds:F0}s, all due at {due:O}");

        DateTime.UtcNow.Should().BeBefore(due, "the burst is only a burst if every job exists before the first one falls due");

        var occurrences = await WaitForAllFinalAsync(jobs, count, TimeSpan.FromMinutes(10));
        var drained = DateTime.UtcNow - due;

        Output.WriteLine($"{count} due jobs drained {drained.TotalSeconds:F0}s after they fell due");

        occurrences.Should().HaveCount(count, "every due job produced exactly one occurrence");
        occurrences.GroupBy(o => o.JobId).Should().OnlyContain(g => g.Count() == 1);
        occurrences.Should().OnlyContain(o => o.State == JobOccurrenceStatus.Completed);

        AssertEachBodyFinishedExactlyOnce(occurrences);
    }

    private static async Task<List<Guid>> CreateManyAsync(int count, Func<int, Task<Guid>> create)
    {
        var ids = new Guid[count];

        await Parallel.ForEachAsync(Enumerable.Range(0, count), new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (i, _) => ids[i] = await create(i));

        return [.. ids];
    }
}

[Collection(RabbitRedisCollection.Name)]
public sealed class Backpressure_RabbitRedis(RabbitRedisStack stack, ITestOutputHelper output) : BackpressureScenarios(stack, output);

[Collection(PostgresOnlyCollection.Name)]
public sealed class Backpressure_PostgresOnly(PostgresOnlyStack stack, ITestOutputHelper output) : BackpressureScenarios(stack, output);
