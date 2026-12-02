using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Milvaion.Infrastructure.Services.Coordination;
using Milvaion.Infrastructure.Services.Postgres;
using Milvaion.Infrastructure.Services.Redis.Utils;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Models;
using Npgsql;
using StackExchange.Redis;

namespace Milvaion.UnitTests.InfrastructureTests;

[Trait("Infrastructure Unit Tests", "PostgreSQL coordination outage unit tests.")]
public class PostgresOutageTests
{
    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static PostgresException Error(string sqlState) => new("message", "FATAL", "FATAL", sqlState);

    [Fact]
    public void IsOutage_ShouldBeTrue_ForAnUnreachableStoreOnly()
    {
        CoordinationOutage.IsOutage(new NpgsqlException("refused")).Should().BeTrue();
        CoordinationOutage.IsOutage(new TimeoutException()).Should().BeTrue();
        CoordinationOutage.IsOutage(new RedisException("down")).Should().BeTrue();
        CoordinationOutage.IsOutage(new RedisCircuitBreakerOpenException("open")).Should().BeTrue();

        foreach (var state in new[] { "57P01", "57P02", "57P03", "53300", "08006" })
            CoordinationOutage.IsOutage(Error(state)).Should().BeTrue(state);

        foreach (var state in new[] { "42P01", "23505", "22P02", "40P01" })
            CoordinationOutage.IsOutage(Error(state)).Should().BeFalse(state);

        CoordinationOutage.IsOutage(new InvalidOperationException()).Should().BeFalse();
        CoordinationOutage.IsOutage(new OperationCanceledException()).Should().BeFalse();
    }

    [Fact]
    public async Task Guard_ShouldThrowErrorsThatAreNotAnOutage()
    {
        var guard = new PostgresOutageGuard(NullLoggerFactory.Instance);

        var action = () => guard.RunAsync<int>(() => throw Error("42P01"), 1);

        await action.Should().ThrowAsync<PostgresException>();
    }

    [Fact]
    public async Task Guard_ShouldStopCallingTheDatabase_AfterRepeatedFailures_AndProbeLater()
    {
        var time = new ManualTime();
        var guard = new PostgresOutageGuard(NullLoggerFactory.Instance, time);
        var calls = 0;

        Task<int> Fail() => guard.RunAsync<int>(() =>
        {
            calls++;

            throw new NpgsqlException("refused");
        }, -1);

        for (var i = 0; i < 20; i++)
            (await Fail()).Should().Be(-1);

        calls.Should().Be(5);

        time.Now += TimeSpan.FromSeconds(31);
        await Fail();
        await Fail();
        calls.Should().Be(6, "one failed probe starts the next pause");

        time.Now += TimeSpan.FromSeconds(31);
        (await guard.RunAsync(() => Task.FromResult(7), -1)).Should().Be(7);
        await Fail();
        await Fail();
        calls.Should().Be(8, "a success closes the circuit again");
    }

    [Fact]
    public async Task Stores_ShouldAnswerWithTheRedisFallbacks_WhenTheDatabaseIsDown()
    {
        // Nothing listens on port 1. A guard per call, so that each call really reaches the database.
        await using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Timeout=2;Username=u;Database=d");

        PostgresOutageGuard Guard() => new(NullLoggerFactory.Instance);
        PostgresLockService Locks() => new(dataSource, Guard());
        PostgresSchedulerStore Scheduler() => new(dataSource, Guard(), NullLoggerFactory.Instance);
        PostgresStatsStore Stats() => new(dataSource, Guard(), NullLoggerFactory.Instance);
        PostgresWorkerStore Workers() => new(dataSource, Guard(), NullLoggerFactory.Instance);

        var id = Guid.CreateVersion7();
        var job = new ScheduledJob { Id = id, JobNameInWorker = "J", ExecuteAt = DateTime.UtcNow };

        (await Locks().TryAcquireLockAsync(id, "w", TimeSpan.FromSeconds(1))).Should().BeFalse();
        (await Locks().TryAcquireLocksBulkAsync([id], "w", TimeSpan.FromSeconds(1))).Should().Equal(new Dictionary<Guid, bool> { [id] = false });
        (await Locks().TryAcquireNamedLockAsync("n", "w", TimeSpan.FromSeconds(1))).Should().BeFalse();
        (await Locks().ReleaseLocksBulkAsync([id], "w")).Should().Be(0);

        (await Scheduler().GetDueJobsAsync(DateTime.UtcNow)).Should().BeEmpty();
        (await Scheduler().RecordDispatcherPollAsync(DateTime.UtcNow, TimeSpan.FromSeconds(1))).Should().BeNull();
        (await Scheduler().GetScheduledTimeAsync(id)).Should().BeNull();
        (await Scheduler().UpdateScheduleAsync(id, DateTime.UtcNow)).Should().BeFalse();
        (await Scheduler().CacheJobDetailsAsync(job)).Should().BeFalse();
        (await Scheduler().TryMarkJobAsRunningAsync(id, id)).Should().BeFalse();
        (await Scheduler().MarkJobAsCompletedAsync(id)).Should().BeFalse("the status tracker retries a completion that was not stored");
        (await Scheduler().GetAllRunningJobIdsAsync()).Should().BeEmpty();

        await Stats().UpdateStatusCountersAsync(JobOccurrenceStatus.Queued, JobOccurrenceStatus.Running);
        (await Stats().GetStatisticsAsync()).Should().BeEmpty();
        (await Stats().GetAverageDurationAsync()).Should().BeNull();

        (await Workers().RegisterWorkerAsync(new WorkerDiscoveryRequest { WorkerId = "w", InstanceId = "i" })).Should().BeFalse();
        (await Workers().BulkUpdateHeartbeatsAsync([("w", "i", 1, 0, 0, DateTime.UtcNow)])).Should().Be(0);
        (await Workers().GetAllWorkersAsync()).Should().BeEmpty();
        (await Workers().GetWorkerCapacityAsync("w")).Should().Be((0, (int?)null));
        (await Workers().RemoveWorkerInstanceAsync("w", "i")).Should().BeFalse();
    }
}
