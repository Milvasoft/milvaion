using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Messaging;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.Services.Postgres;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Utils;
using Npgsql;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Services;

/// <summary>
/// Integration tests for the PostgreSQL transport. Every "instance" has its own connection pool and signal bus.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class PostgresTransportTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _queueName = "transport_test_queue";

    private readonly List<Func<ValueTask>> _cleanup = [];

    private sealed record Instance(PostgresMessageQueue Queue, PostgresConsumerTransport Transport, PostgresJobPublisher Publisher);

    private ILoggerFactory LoggerFactory => _serviceProvider.GetRequiredService<ILoggerFactory>();

    public override async Task DisposeAsync()
    {
        foreach (var dispose in Enumerable.Reverse(_cleanup))
            await dispose();

        await base.DisposeAsync();
    }

    private Instance New(int leaseSeconds = 60, int pollMs = 200, int maxDeliveries = 10)
    {
        var dataSource = NpgsqlDataSource.Create($"{_factory.GetConnectionString()};Maximum Pool Size=10");
        var signals = new PostgresSignalBus(dataSource, LoggerFactory);
        var options = Options.Create(new PostgresTransportOptions { LeaseSeconds = leaseSeconds, PollIntervalMs = pollMs, MaxDeliveries = maxDeliveries });
        var queue = new PostgresMessageQueue(dataSource, options);

        _cleanup.Add(dataSource.DisposeAsync);
        _cleanup.Add(signals.DisposeAsync);

        return new Instance(queue, new PostgresConsumerTransport(queue, signals, options, LoggerFactory), new PostgresJobPublisher(queue, LoggerFactory));
    }

    private async Task<IMessageConsumer> ConsumeAsync(Instance instance, Func<IMessageDelivery, Task> handler, ushort prefetch = 10, string queue = _queueName)
    {
        var consumer = await instance.Transport.StartConsumerAsync(new ConsumerSubscription(queue, prefetch, "test"), handler, CancellationToken.None);

        _cleanup.Add(consumer.DisposeAsync);

        return consumer;
    }

    private static Task<bool> PublishAsync(Instance instance, string body, int priority = 0, string queue = _queueName)
        => instance.Queue.PublishAsync(queue, Encoding.UTF8.GetBytes(body), new Dictionary<string, string> { ["h"] = "v" }, "mid", "cid", priority, CancellationToken.None);

    private static string Text(IMessageDelivery delivery) => Encoding.UTF8.GetString(delivery.Body.Span);

    private static async Task WaitUntilAsync(Func<bool> condition, int seconds = 15)
    {
        var watch = Stopwatch.StartNew();

        while (!condition() && watch.Elapsed < TimeSpan.FromSeconds(seconds))
            await Task.Delay(50);
    }

    [Fact]
    public async Task Publish_IsRefused_UntilTheQueueIsDeclared()
    {
        var x = New();

        (await PublishAsync(x, "a")).Should().BeFalse();

        await x.Queue.DeclareAsync([_queueName], CancellationToken.None);

        (await PublishAsync(x, "a")).Should().BeTrue();
    }

    [Fact]
    public async Task Consumer_ReceivesBodyHeadersAndIds_AndAckDeletes()
    {
        var x = New();
        var received = new ConcurrentQueue<IMessageDelivery>();

        await ConsumeAsync(x, async delivery =>
        {
            received.Enqueue(delivery);
            await delivery.AckAsync(CancellationToken.None);
        });

        await PublishAsync(x, "hello");
        await WaitUntilAsync(() => !received.IsEmpty);

        received.TryDequeue(out var message).Should().BeTrue();
        Text(message).Should().Be("hello");
        message.MessageId.Should().Be("mid");
        message.CorrelationId.Should().Be("cid");
        message.Headers["h"].Should().Be("v");
        (await x.Queue.GetDepthsAsync(_queueName, CancellationToken.None)).Single().Should().Be(new PostgresQueueDepth(_queueName, 0, 0, 1));
    }

    [Fact]
    public async Task Claims_NeverOverlap_WhenSeveralConnectionsCompete()
    {
        var instances = Enumerable.Range(0, 6).Select(_ => New()).ToList();

        await instances[0].Queue.DeclareAsync([_queueName], CancellationToken.None);

        for (var i = 0; i < 200; i++)
            await PublishAsync(instances[0], $"m{i}");

        var claimed = await Task.WhenAll(instances.Select(async x =>
        {
            var ids = new List<long>();

            while (await x.Queue.ClaimAsync(_queueName, 7, CancellationToken.None) is { Count: > 0 } batch)
                ids.AddRange(batch.Select(m => m.Id));

            return ids;
        }));

        var all = claimed.SelectMany(c => c).ToList();

        all.Should().OnlyHaveUniqueItems();
        all.Should().HaveCount(200);
    }

    [Fact]
    public async Task Claim_TakesHigherPriorityFirst_ThenTheOldest()
    {
        var x = New();

        await x.Queue.DeclareAsync([_queueName], CancellationToken.None);
        await PublishAsync(x, "low");
        await PublishAsync(x, "high", 5);
        await PublishAsync(x, "low2");

        var batch = await x.Queue.ClaimAsync(_queueName, 10, CancellationToken.None);

        batch.Select(m => Encoding.UTF8.GetString(m.Body)).Should().Equal("high", "low", "low2");
    }

    [Fact]
    public async Task Message_IsRedelivered_AfterItsConsumerCrashed_AndTheOldLeaseIsWorthless()
    {
        var crashed = New(leaseSeconds: 2);
        var other = New(leaseSeconds: 30);

        await crashed.Queue.DeclareAsync([_queueName], CancellationToken.None);
        await PublishAsync(crashed, "a");

        // Claimed and never renewed or settled: what a killed process leaves behind.
        var lost = (await crashed.Queue.ClaimAsync(_queueName, 1, CancellationToken.None)).Single();
        var received = new ConcurrentQueue<IMessageDelivery>();

        await ConsumeAsync(other, delivery =>
        {
            received.Enqueue(delivery);

            return Task.CompletedTask;
        });

        await Task.Delay(1000);
        received.Should().BeEmpty("the lease is still running");

        await WaitUntilAsync(() => !received.IsEmpty);
        received.Should().ContainSingle();

        (await crashed.Queue.AckAsync(lost, CancellationToken.None)).Should().BeFalse();
        (await crashed.Queue.RequeueAsync([lost], TimeSpan.Zero, CancellationToken.None)).Should().Be(0);
        (await crashed.Queue.RenewAsync([lost], CancellationToken.None)).Should().Be(0);

        await received.Single().AckAsync(CancellationToken.None);
        (await other.Queue.GetDepthsAsync(_queueName, CancellationToken.None)).Single().Should().Be(new PostgresQueueDepth(_queueName, 0, 0, 1));
    }

    [Fact]
    public async Task RunningConsumer_KeepsItsMessage_BeyondTheLease()
    {
        var x = New(leaseSeconds: 1);
        var deliveries = 0;

        await ConsumeAsync(x, _ =>
        {
            Interlocked.Increment(ref deliveries);

            return Task.CompletedTask;
        });

        await PublishAsync(x, "slow");
        await Task.Delay(4000);

        deliveries.Should().Be(1);
    }

    [Fact]
    public async Task DisposedConsumer_GivesItsMessagesBack()
    {
        var x = New(leaseSeconds: 60);
        var received = 0;

        var consumer = await ConsumeAsync(x, _ =>
        {
            Interlocked.Increment(ref received);

            return Task.CompletedTask;
        });

        await PublishAsync(x, "a");
        await WaitUntilAsync(() => received == 1);
        await consumer.DisposeAsync();

        var again = (await x.Queue.ClaimAsync(_queueName, 1, CancellationToken.None)).Single();

        again.DeliveryCount.Should().Be(1, "a message given back does not count as delivered");
    }

    [Fact]
    public async Task Consumers_AreCountedAcrossInstances_AndCrashedOnesExpire()
    {
        var first = New();
        var second = New();

        async Task<long> CountAsync() => (await first.Queue.GetDepthsAsync(_queueName, CancellationToken.None)).Single().Consumers;

        await ConsumeAsync(first, _ => Task.CompletedTask);

        var consumer = await ConsumeAsync(second, _ => Task.CompletedTask);

        (await CountAsync()).Should().Be(2);

        await consumer.DisposeAsync();
        (await CountAsync()).Should().Be(1);

        // A record nobody renews is what a killed process leaves behind.
        await New(leaseSeconds: 1).Queue.ReportConsumerAsync(Guid.CreateVersion7(), _queueName, CancellationToken.None);
        (await CountAsync()).Should().Be(2);

        await Task.Delay(1500);
        (await CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Prefetch_LimitsUnsettledMessages()
    {
        var x = New();
        var held = new ConcurrentQueue<IMessageDelivery>();

        await ConsumeAsync(x, delivery =>
        {
            held.Enqueue(delivery);

            return Task.CompletedTask;
        }, prefetch: 3);

        for (var i = 0; i < 10; i++)
            await PublishAsync(x, $"m{i}");

        await WaitUntilAsync(() => held.Count >= 3);
        await Task.Delay(1000);
        held.Should().HaveCount(3);

        held.TryDequeue(out var first);
        await first.AckAsync(CancellationToken.None);
        await WaitUntilAsync(() => held.Count >= 3);

        held.Should().HaveCount(3);
    }

    [Fact]
    public async Task Nack_RequeuesOrDeadLetters()
    {
        var x = New();
        var seen = new ConcurrentQueue<string>();

        await ConsumeAsync(x, async delivery =>
        {
            seen.Enqueue(Text(delivery));

            await delivery.NackAsync(requeue: Text(delivery) == "again" && seen.Count(s => s == "again") == 1, CancellationToken.None);
        });

        await PublishAsync(x, "again");
        await PublishAsync(x, "bad");
        await WaitUntilAsync(() => seen.Count >= 3);
        await Task.Delay(300);

        seen.Count(s => s == "again").Should().Be(2);
        seen.Count(s => s == "bad").Should().Be(1);

        var dead = await x.Queue.ClaimAsync(_queueName + PostgresMessageQueue.DeadSuffix, 10, CancellationToken.None);

        dead.Should().HaveCount(2);
        dead.Should().OnlyContain(m => (string)m.Headers["x-death-queue"] == _queueName && (string)m.Headers["x-dlq-reason"] == "Rejected");
    }

    [Fact]
    public async Task Sweep_DeadLettersAJobThatKeepsCrashingItsConsumer()
    {
        var x = New(leaseSeconds: 1, maxDeliveries: 2);
        var queue = PostgresMessageQueue.JobQueue(1, "w1");

        await x.Queue.DeclareAsync([queue], CancellationToken.None);
        await PublishAsync(x, "poison", queue: queue);

        for (var i = 0; i < 2; i++)
        {
            (await x.Queue.ClaimAsync(queue, 1, CancellationToken.None)).Should().ContainSingle();
            (await x.Queue.SweepAsync(CancellationToken.None)).Should().Be(0, "its lease is still running");
            await Task.Delay(1300);
        }

        (await x.Queue.ClaimAsync(queue, 1, CancellationToken.None)).Should().BeEmpty();
        (await x.Queue.SweepAsync(CancellationToken.None)).Should().Be(1);

        var dead = (await x.Queue.ClaimAsync(WorkerConstant.Queues.FailedOccurrences, 1, CancellationToken.None)).Single();

        dead.Headers["x-dlq-reason"].Should().Be("MaxDeliveries");
        dead.CorrelationId.Should().Be("cid");
    }

    [Fact]
    public async Task Notification_WakesTheConsumerBeforeTheNextPoll_AndPollingWorksWithoutIt()
    {
        var notified = New(pollMs: 60_000);
        var received = new ConcurrentQueue<string>();

        await ConsumeAsync(notified, async delivery =>
        {
            received.Enqueue(Text(delivery));
            await delivery.AckAsync(CancellationToken.None);
        });

        await Task.Delay(500);
        await PublishAsync(notified, "notified");
        await WaitUntilAsync(() => !received.IsEmpty, 10);
        received.Should().Equal("notified");

        // Inserted without NOTIFY, which is what a lost notification looks like.
        var polling = New(pollMs: 200);
        const string polledQueue = _queueName + "_polled";

        await ConsumeAsync(polling, async delivery =>
        {
            received.Enqueue(Text(delivery));
            await delivery.AckAsync(CancellationToken.None);
        }, queue: polledQueue);

        await using var connection = new NpgsqlConnection(_factory.GetConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("""INSERT INTO "TransportMessages" ("Queue", "Body") VALUES (@q, 'polled'::bytea)""", connection);
        command.Parameters.AddWithValue("q", polledQueue);
        await command.ExecuteNonQueryAsync();

        await WaitUntilAsync(() => received.Count == 2, 10);
        received.Should().Equal("notified", "polled");
    }

    [Fact]
    public async Task JobPublisher_QueuesForTheWorker_AndKeepsSecretReferencesUnresolved()
    {
        var x = New();
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            ProjectId = 1,
            JobNameInWorker = "SendEmailJob",
            WorkerId = "Email-Worker",
            RoutingPattern = "email-worker.sendemail.*",
            JobData = """{"password":"{{secret:smtp}}"}""",
            ExecuteAt = DateTime.UtcNow,
            Priority = 3
        };
        var occurrenceId = Guid.CreateVersion7();

        (await x.Publisher.PublishJobAsync(job, occurrenceId)).Should().BeFalse("the worker has no queue yet");

        await x.Queue.DeclareAsync([PostgresMessageQueue.JobQueue(1, "email-worker")], CancellationToken.None);

        (await x.Publisher.PublishJobAsync(job, occurrenceId)).Should().BeTrue();
        (await x.Publisher.GetQueueMessageCountAsync(job.RoutingPattern)).Should().Be(1);

        var message = (await x.Queue.ClaimAsync(PostgresMessageQueue.JobQueue(1, "email-worker"), 1, CancellationToken.None)).Single();

        message.CorrelationId.Should().Be(occurrenceId.ToString());
        message.MessageId.Should().Be(job.Id.ToString());
        Encoding.UTF8.GetString(message.Body).Should().Contain("{{secret:smtp}}");
        (await x.Publisher.GetQueueMessageCountAsync(job.RoutingPattern)).Should().Be(0);
    }
}
