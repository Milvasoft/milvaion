using FluentAssertions;
using Milvaion.ChaosTests.Infrastructure;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Xunit.Abstractions;

namespace Milvaion.ChaosTests.Scenarios;

/// <summary>
/// Jobs that hang, time out, always fail, or arrive as garbage.
/// </summary>
public abstract class FailingJobScenarios(ChaosStack stack, ITestOutputHelper output) : ChaosTestBase(stack, output)
{
    [Fact]
    public async Task JobRunsPastItsTimeout_IsMarkedTimedOut()
    {
        var workerId = NewWorkerId();

        await Stack.StartWorkerAsync(workerId);

        var jobId = await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 60000, tickMs = 500 }, executionTimeoutSeconds: 3);
        var occurrenceId = await Api.TriggerAsync(jobId);

        var occurrence = await WaitForStatusAsync(occurrenceId, JobOccurrenceStatus.TimedOut, JobOccurrenceStatus.Completed, JobOccurrenceStatus.Failed);

        occurrence.State.Should().Be(JobOccurrenceStatus.TimedOut);
        occurrence.Exception.Should().Contain("timeout");
        Ledger.Starts(occurrenceId).Should().Be(1, "a timed out job is not retried");
        Ledger.Finishes(occurrenceId).Should().Be(0);
    }

    [Fact]
    public async Task JobIgnoresCancellationAndHangs_IsStillMarkedTimedOut()
    {
        var workerId = NewWorkerId();

        await Stack.StartWorkerAsync(workerId);

        // The body ignores its token and would run for two minutes.
        var jobId = await Api.CreateJobAsync(workerId, "ChaosHangJob", new { durationMs = 120000 }, executionTimeoutSeconds: 3);
        var occurrenceId = await Api.TriggerAsync(jobId);

        await WaitForLedgerStartsAsync(occurrenceId, 1);

        var occurrence = await WaitForStatusAsync(occurrenceId, JobOccurrenceStatus.TimedOut, JobOccurrenceStatus.Completed, JobOccurrenceStatus.Failed, JobOccurrenceStatus.Unknown);

        occurrence.State.Should().Be(JobOccurrenceStatus.TimedOut);
        (occurrence.EndTime!.Value - occurrence.StartTime!.Value).Should().BeLessThan(TimeSpan.FromSeconds(30), "the timeout fires without waiting for the body");
    }

    [Fact]
    public async Task AlwaysFailingJob_EndsInTheDeadLetterPathAfterMaxRetries_AndDoesNotBlockTheQueue()
    {
        var workerId = NewWorkerId();

        await Stack.StartWorkerAsync(workerId);

        var failing = await Api.CreateJobAsync(workerId, "ChaosFailingJob");

        var failingOccurrence = await Api.TriggerAsync(failing);
        var healthyOccurrences = new List<Guid>();

        // Separate jobs: a job with a running occurrence refuses another trigger.
        for (var i = 0; i < 5; i++)
            healthyOccurrences.Add(await Api.TriggerAsync(await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 500, tickMs = 250 })));

        // Healthy jobs go through while the failing one waits for its retries.
        foreach (var id in healthyOccurrences)
            await WaitForStatusAsync(id, JobOccurrenceStatus.Completed);

        var failed = await WaitForStatusAsync(failingOccurrence, JobOccurrenceStatus.Failed);

        failed.Exception.Should().Contain("Chaos failure");
        Ledger.Starts(failingOccurrence).Should().Be(3, "the first attempt and two retries (JobConsumers:ChaosFailingJob:MaxRetries = 2)");

        await Wait.UntilAsync(async () => await Db.FailedOccurrenceAsync(failingOccurrence) != null, Outcome, () => "the dead letter record");

        var record = await Db.FailedOccurrenceAsync(failingOccurrence);

        record!.Value.RetryCount.Should().Be(2);
        (await Db.FailedOccurrenceCountAsync(failingOccurrence)).Should().Be(1, "one failure record per occurrence");

        var logs = await WaitForLogsAsync(failingOccurrence, l => l.Count(x => x.Message == "chaos failing body started") >= 3, "the logs of every attempt");

        logs.Count(l => l.Message == "chaos failing body started").Should().Be(3, "the logs of every attempt are kept");
    }

    [Fact]
    public async Task PoisonMessage_IsSetAsideAndDoesNotBlockTheQueue()
    {
        var workerId = NewWorkerId();

        await Stack.StartWorkerAsync(workerId);

        var healthy = await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 300, tickMs = 100 });

        // Make sure the queue exists and works, then put garbage into it.
        await WaitForStatusAsync(await Api.TriggerAsync(healthy), JobOccurrenceStatus.Completed);

        await PublishPoisonAsync(workerId);

        var after = new List<Guid>();

        for (var i = 0; i < 5; i++)
            after.Add(await Api.TriggerAsync(await Api.CreateJobAsync(workerId, "ChaosJob", new { durationMs = 300, tickMs = 100 })));

        foreach (var id in after)
            await WaitForStatusAsync(id, JobOccurrenceStatus.Completed);

        await Wait.UntilAsync(async () => await PoisonGoneAsync(workerId), Outcome, () => "the poison message to leave the job queue");
    }

    /// <summary>
    /// Puts an unreadable message into the worker's job queue, bypassing the API.
    /// </summary>
    protected abstract Task PublishPoisonAsync(string workerId);

    /// <summary>
    /// Whether the job queue has nothing left: the poison message was dead-lettered, not requeued for ever.
    /// </summary>
    protected abstract Task<bool> PoisonGoneAsync(string workerId);
}

[Collection(RabbitRedisCollection.Name)]
public sealed class FailingJobs_RabbitRedis(RabbitRedisStack stack, ITestOutputHelper output) : FailingJobScenarios(stack, output)
{
    private RabbitMQ.Client.ConnectionFactory Factory => new() { HostName = "127.0.0.1", Port = Stack.RabbitMqPort, UserName = "guest", Password = "guest" };

    private static string Queue(string workerId) => $"scheduled_jobs_queue.{workerId}.chaos.wildcard";

    protected override async Task PublishPoisonAsync(string workerId)
    {
        await using var connection = await Factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();

        await channel.BasicPublishAsync("", Queue(workerId), true, new RabbitMQ.Client.BasicProperties { Persistent = true }, "this is not a job {"u8.ToArray());
    }

    protected override async Task<bool> PoisonGoneAsync(string workerId)
    {
        await using var connection = await Factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();

        var queue = await channel.QueueDeclarePassiveAsync(Queue(workerId));

        return queue.MessageCount == 0;
    }
}

[Collection(PostgresOnlyCollection.Name)]
public sealed class FailingJobs_PostgresOnly(PostgresOnlyStack stack, ITestOutputHelper output) : FailingJobScenarios(stack, output)
{
    // The gateway's queue of the default project's jobs of this worker.
    private static string Queue(string workerId) => $"scheduled_jobs_queue.1.{workerId.ToLowerInvariant()}";

    protected override Task PublishPoisonAsync(string workerId)
        => Db.ExecuteAsync("""
            INSERT INTO "TransportMessages" ("Queue", "Body", "Headers", "MessageId", "CorrelationId", "Priority")
            VALUES (@queue, convert_to('this is not a job {', 'UTF8'), '{}'::jsonb, 'poison', 'poison', 0)
            """, new { queue = Queue(workerId) });

    protected override async Task<bool> PoisonGoneAsync(string workerId)
        => await Db.ScalarAsync<long>("""SELECT count(*) FROM "TransportMessages" WHERE "Queue" = @queue""", new { queue = Queue(workerId) }) == 0;
}
