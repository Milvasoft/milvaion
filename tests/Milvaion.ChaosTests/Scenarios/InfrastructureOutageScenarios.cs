using FluentAssertions;
using Milvaion.ChaosTests.Infrastructure;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Xunit.Abstractions;

namespace Milvaion.ChaosTests.Scenarios;

/// <summary>
/// PostgreSQL goes away for a while: restarted, or frozen so that connections hang instead of failing.
/// </summary>
public abstract class DatabaseOutageScenarios(ChaosStack stack, ITestOutputHelper output) : ChaosTestBase(stack, output)
{
    [Fact]
    public async Task PostgresRestartsWhileJobsRun_StatusesAndLogsAreNotLost()
        => await RunThroughOutageAsync(() => ChaosStack.RestartAsync(Stack.Postgres, TimeSpan.FromSeconds(8)));

    [Fact]
    public async Task PostgresFreezesWhileJobsRun_StatusesAndLogsAreNotLost()
        => await RunThroughOutageAsync(() => ChaosStack.PauseAsync(Stack.Postgres, TimeSpan.FromSeconds(15)));

    private async Task RunThroughOutageAsync(Func<Task> outage)
    {
        var workerId = NewWorkerId();

        await Stack.StartWorkerAsync(workerId, new Dictionary<string, string> { ["Worker__MaxParallelJobs"] = "8", ["JobConsumers__ChaosJob__MaxParallelJobs"] = "8" });

        // Running across the outage, finishing during it, and falling due during it.
        var running = new List<Guid>();

        for (var i = 0; i < 6; i++)
            running.Add(await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = i % 2 == 0 ? 6000 : 20000, tickMs = 500 }));

        var occurrenceIds = new List<Guid>();

        foreach (var job in running)
            occurrenceIds.Add(await Api.TriggerAsync(job));

        var dueDuringOutage = new List<Guid>();
        var due = DateTime.UtcNow.AddSeconds(12);

        for (var i = 0; i < 4; i++)
            dueDuringOutage.Add(await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 2000, tickMs = 500 }, executeAt: due));

        await Wait.UntilAsync(() => occurrenceIds.All(id => Ledger.Starts(id) >= 1), Outcome, () => "every triggered body to start");

        Output.WriteLine($"Outage starts at {DateTime.UtcNow:O}");
        await outage();
        Output.WriteLine($"Outage ends at {DateTime.UtcNow:O}");

        var all = running.Concat(dueDuringOutage).ToList();
        var occurrences = await WaitForAllFinalAsync(all, all.Count);

        occurrences.Should().HaveCount(all.Count);
        occurrences.GroupBy(o => o.JobId).Should().OnlyContain(g => g.Count() == 1, "nothing is dispatched twice");
        occurrences.Should().OnlyContain(o => o.State == JobOccurrenceStatus.Completed, "status updates sent during the outage reach the database once it is back");

        AssertEachBodyFinishedExactlyOnce(occurrences);

        foreach (var occurrence in occurrences)
            (await Db.LogsAsync(occurrence.Id)).Should().Contain(l => l.Message == "chaos body finished", $"the logs of {occurrence.Id} written during the outage are kept");

        Stack.Api(0).IsRunning.Should().BeTrue("the API rides out a database outage without dying");
    }
}

[Collection(RabbitRedisCollection.Name)]
public sealed class DatabaseOutage_RabbitRedis(RabbitRedisStack stack, ITestOutputHelper output) : DatabaseOutageScenarios(stack, output);

[Collection(PostgresOnlyCollection.Name)]
public sealed class DatabaseOutage_PostgresOnly(PostgresOnlyStack stack, ITestOutputHelper output) : DatabaseOutageScenarios(stack, output);

/// <summary>
/// The broker and the coordination store of the Redis + RabbitMQ topology restart.
/// </summary>
[Collection(RabbitRedisCollection.Name)]
public sealed class BrokerOutage_RabbitRedis(RabbitRedisStack stack, ITestOutputHelper output) : ChaosTestBase(stack, output)
{
    [Fact]
    public async Task RabbitMqRestarts_QueuedMessagesSurviveAndWorkersReconnect()
    {
        var workerId = NewWorkerId();

        // Two slots for ten jobs: most of them wait in the broker's queue when it restarts.
        await Stack.StartWorkerAsync(workerId, new Dictionary<string, string> { ["Worker__MaxParallelJobs"] = "2", ["JobConsumers__ChaosJob__MaxParallelJobs"] = "2" });

        var jobs = new List<Guid>();

        for (var i = 0; i < 10; i++)
            jobs.Add(await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 3000, tickMs = 500 }));

        foreach (var job in jobs)
            await Api.TriggerAsync(job);

        await Wait.UntilAsync(async () => (await Db.OccurrencesOfJobsAsync(jobs)).Count(o => o.State == JobOccurrenceStatus.Running) >= 2, Outcome, () => "two jobs to run");

        await ChaosStack.RestartAsync(Stack.RabbitMq, TimeSpan.FromSeconds(3));

        var occurrences = await WaitForAllFinalAsync(jobs, jobs.Count);

        occurrences.Should().OnlyContain(o => o.State == JobOccurrenceStatus.Completed, "durable queues keep the waiting messages across the restart");
        AssertEachBodyFinishedExactlyOnce(occurrences);

        // The worker reconnected by itself: a job triggered now runs too.
        var after = await Api.TriggerAsync(jobs[0]);

        await WaitForStatusAsync(after, JobOccurrenceStatus.Completed);
    }

    [Fact]
    public async Task RedisRestarts_ScheduleAndDispatchRecover()
    {
        var workerId = NewWorkerId();

        await Stack.StartWorkerAsync(workerId);

        var due = DateTime.UtcNow.AddSeconds(20);
        var jobs = new List<Guid>();

        for (var i = 0; i < 5; i++)
            jobs.Add(await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 1000, tickMs = 500 }, executeAt: due));

        var recurring = await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 100, tickMs = 100 }, cron: "*/3 * * * * *", executeAt: DateTime.UtcNow.AddSeconds(3), concurrentExecutionPolicy: 1);

        await ChaosStack.RestartAsync(Stack.Redis, TimeSpan.FromSeconds(5));
        var restartedAt = DateTime.UtcNow;

        // Jobs that fell due around the outage still run, once.
        var occurrences = await WaitForAllFinalAsync(jobs, jobs.Count);

        occurrences.Should().OnlyContain(o => o.State == JobOccurrenceStatus.Completed);
        occurrences.GroupBy(o => o.JobId).Should().OnlyContain(g => g.Count() == 1);
        AssertEachBodyFinishedExactlyOnce(occurrences);

        // The recurring schedule goes on after the restart.
        await Wait.UntilAsync(async () => (await Db.OccurrencesOfJobsAsync([recurring])).Count(o => o.CreatedAt > restartedAt.AddSeconds(2) && o.State == JobOccurrenceStatus.Completed) >= 2,
                              Outcome, () => "the recurring job to fire again after Redis came back");

        await Api.DeleteJobAsync(recurring);
    }

    [Fact]
    public async Task RedisLosesItsData_ScheduleIsRebuiltWithoutAnApiRestart()
    {
        var workerId = NewWorkerId();

        await Stack.StartWorkerAsync(workerId);

        var due = DateTime.UtcNow.AddSeconds(25);
        var jobs = new List<Guid>();

        for (var i = 0; i < 5; i++)
            jobs.Add(await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 500, tickMs = 250 }, executeAt: due));

        var recurring = await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 100, tickMs = 100 }, cron: "*/3 * * * * *", executeAt: DateTime.UtcNow.AddSeconds(3), concurrentExecutionPolicy: 1);

        // A Redis replaced by an empty one, or flushed by an operator.
        var flush = await Stack.Redis.ExecAsync(["redis-cli", "FLUSHALL"]);

        flush.ExitCode.Should().Be(0);
        var flushedAt = DateTime.UtcNow;

        var occurrences = await WaitForAllFinalAsync(jobs, jobs.Count);

        occurrences.Should().OnlyContain(o => o.State == JobOccurrenceStatus.Completed, "the one-time jobs that were waiting in the lost schedule still run");
        AssertEachBodyFinishedExactlyOnce(occurrences);

        await Wait.UntilAsync(async () => (await Db.OccurrencesOfJobsAsync([recurring])).Count(o => o.CreatedAt > flushedAt) >= 2,
                              Outcome, () => "the recurring job to fire again after the schedule was lost");

        await Api.DeleteJobAsync(recurring);
    }
}
