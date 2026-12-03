using FluentAssertions;
using Hangfire;
using Hangfire.Common;
using Hangfire.InMemory;
using Microsoft.Extensions.Options;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Utils;
using Quartz;
using Quartz.Impl;
using Quartz.Impl.Matchers;
using RabbitMQ.Client;
using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Text;
using System.Text.Json;
using Xunit.Abstractions;
using HangfireFilter = Milvasoft.Milvaion.Sdk.Worker.Hangfire.Filters.MilvaionJobFilter;
using HangfirePublisher = Milvasoft.Milvaion.Sdk.Worker.Hangfire.Services.ExternalJobPublisher;
using QuartzListener = Milvasoft.Milvaion.Sdk.Worker.Quartz.Listeners.MilvaionJobListener;
using QuartzPublisher = Milvasoft.Milvaion.Sdk.Worker.Quartz.Services.ExternalJobPublisher;

namespace Milvaion.IntegrationTests.WorkerSdk;

/// <summary>
/// The Quartz.NET and Hangfire integrations while RabbitMQ is unreachable: the host's jobs must run on schedule,
/// and the events of those runs must reach Milvaion's queue, in order, once the broker is back.
/// The broker sits behind a proxy that accepts connections and never answers while it is down, which is how a stopped
/// broker behind Docker's port forwarding or a load balancer looks to a client.
/// </summary>
[Collection(nameof(WorkerSdkTestCollection))]
public class ExternalSchedulerBrokerOutageTests(WorkerSdkContainerFixture fixture, ITestOutputHelper output) : WorkerSdkTestBase(fixture, output)
{
    private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };
    private static readonly TimeSpan _interval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan _outage = TimeSpan.FromSeconds(4);

    // A run may start this much after its scheduled time. Quartz itself starts runs within a few milliseconds.
    private static readonly TimeSpan _maxStartDelay = TimeSpan.FromMilliseconds(750);

    [Fact]
    public async Task Quartz_BrokerDown_JobsRunOnSchedule_AndEventsArriveInOrderWhenBrokerReturns()
    {
        await PurgeQueueAsync(WorkerConstant.Queues.ExternalJobOccurrence);

        await using var proxy = new ToggleableTcpProxy(GetRabbitMqHost(), GetRabbitMqPort(), startUp: false);
        var outboxDir = NewOutboxDir();
        var options = CreateOptions(proxy.Port, "Quartz", outboxDir);

        var publisher = new QuartzPublisher(options, GetLoggerFactory());
        var listener = new QuartzListener(publisher, options, GetLoggerFactory());

        var runs = new ConcurrentQueue<(DateTime Scheduled, DateTime Started)>();
        var jobName = $"outage-probe-{Guid.CreateVersion7():N}";

        var scheduler = await new StdSchedulerFactory(new NameValueCollection
        {
            ["quartz.scheduler.instanceName"] = jobName,
            ["quartz.threadPool.maxConcurrency"] = "10"
        }).GetScheduler();

        scheduler.ListenerManager.AddJobListener(listener, GroupMatcher<JobKey>.AnyGroup());
        scheduler.Context.Put(nameof(RecordingQuartzJob), runs);

        var job = JobBuilder.Create<RecordingQuartzJob>().WithIdentity(jobName).Build();
        var trigger = TriggerBuilder.Create()
                                    .StartNow()
                                    .WithSimpleSchedule(s => s.WithInterval(_interval).RepeatForever().WithMisfireHandlingInstructionFireNow())
                                    .Build();

        await scheduler.ScheduleJob(job, trigger);
        await scheduler.Start();

        await Task.Delay(_outage);

        await StopQuietlyAsync(scheduler.Standby());
        await StopQuietlyAsync(scheduler.Shutdown(waitForJobsToComplete: true));

        // Jobs ran on schedule although the broker never answered.
        var expected = (int)(_outage / _interval);
        var executed = runs.ToArray();

        _output.WriteLine($"Quartz ran {executed.Length} of about {expected} due runs while the broker was down");

        executed.Length.Should().BeGreaterThanOrEqualTo(expected * 3 / 4, "the integration must not hold up Quartz while the broker is unreachable");
        executed.Max(r => r.Started - r.Scheduled).Should().BeLessThan(_maxStartDelay);

        // The broker comes back: everything buffered reaches Milvaion's queue, in order.
        proxy.Up();

        var events = await CollectOccurrenceEventsAsync($"DEFAULT.{jobName}", executed.Length * 2, TimeSpan.FromSeconds(30));

        await StopQuietlyAsync(publisher.DisposeAsync().AsTask());

        AssertLifecycleInOrder(events, executed.Length);
    }

    [Fact]
    public async Task Hangfire_BrokerDown_JobsRunWithoutDelay_AndEventsArriveInOrderWhenBrokerReturns()
    {
        await PurgeQueueAsync(WorkerConstant.Queues.ExternalJobOccurrence);

        await using var proxy = new ToggleableTcpProxy(GetRabbitMqHost(), GetRabbitMqPort(), startUp: false);
        var outboxDir = NewOutboxDir();
        var options = CreateOptions(proxy.Port, "Hangfire", outboxDir);

        var publisher = new HangfirePublisher(options, GetLoggerFactory());
        var filter = new HangfireFilter(publisher, options, new ExternalJobRegistry(), GetLoggerFactory());

        var storage = new InMemoryStorage();
        var filters = new JobFilterCollection();
        filters.Add(filter);

        var client = new BackgroundJobClient(storage, filters);

        RecordingHangfireJob.Runs.Clear();

        var enqueued = 0;

        using (var server = new BackgroundJobServer(new BackgroundJobServerOptions { WorkerCount = 4, FilterProvider = filters, ServerName = "outage-probe" }, storage))
        {
            var until = DateTime.UtcNow + _outage;

            while (DateTime.UtcNow < until)
            {
                var queuedAt = DateTime.UtcNow;
                client.Enqueue(() => RecordingHangfireJob.Run(queuedAt));
                enqueued++;

                await Task.Delay(_interval);
            }

            // Let the last job finish.
            var deadline = DateTime.UtcNow.AddSeconds(5);

            while (RecordingHangfireJob.Runs.Count < enqueued && DateTime.UtcNow < deadline)
                await Task.Delay(50);

            server.SendStop();
            await StopQuietlyAsync(Task.Run(server.Dispose));
        }

        var executed = RecordingHangfireJob.Runs.ToArray();

        _output.WriteLine($"Hangfire ran {executed.Length} of {enqueued} enqueued jobs while the broker was down");

        executed.Length.Should().Be(enqueued, "the integration must not hold up Hangfire while the broker is unreachable");
        executed.Max(r => r.Started - r.Queued).Should().BeLessThan(_maxStartDelay);

        proxy.Up();

        var events = await CollectOccurrenceEventsAsync($"{nameof(RecordingHangfireJob)}.{nameof(RecordingHangfireJob.Run)}", executed.Length * 2, TimeSpan.FromSeconds(30));

        await StopQuietlyAsync(publisher.DisposeAsync().AsTask());

        AssertLifecycleInOrder(events, executed.Length);
    }

    #region Jobs

    public sealed class RecordingQuartzJob : IJob
    {
        public Task Execute(IJobExecutionContext context)
        {
            var runs = (ConcurrentQueue<(DateTime, DateTime)>)context.Scheduler.Context.Get(nameof(RecordingQuartzJob));
            runs.Enqueue((context.ScheduledFireTimeUtc?.UtcDateTime ?? DateTime.UtcNow, DateTime.UtcNow));
            return Task.CompletedTask;
        }
    }

    public static class RecordingHangfireJob
    {
        public static ConcurrentQueue<(DateTime Queued, DateTime Started)> Runs { get; } = new();

        public static void Run(DateTime queuedAt) => Runs.Enqueue((queuedAt, DateTime.UtcNow));
    }

    #endregion

    #region Helpers

    private IOptions<WorkerOptions> CreateOptions(int port, string source, string outboxDir) => Options.Create(new WorkerOptions
    {
        WorkerId = $"{source.ToLowerInvariant()}-outage-{Guid.CreateVersion7():N}",
        RabbitMQ = new RabbitMQSettings
        {
            Host = "127.0.0.1",
            Port = port,
            Username = "guest",
            Password = "guest",
            VirtualHost = "/"
        },
        OfflineResilience = new OfflineResilienceSettings { LocalStoragePath = outboxDir },
        ExternalScheduler = new MilvaionExternalSchedulerOptions
        {
            Source = source,
            ConnectTimeoutSeconds = 1,
            RetryIntervalSeconds = 1
        }
    });

    private static string NewOutboxDir() => Path.Combine(Path.GetTempPath(), "milvaion-outbox-tests", Guid.CreateVersion7().ToString("N"));

    /// <summary>
    /// Awaits a shutdown step for a bounded time: a blocked integration must fail the assertions, not hang the test run.
    /// </summary>
    private async Task StopQuietlyAsync(Task task)
    {
        try
        {
            await task.WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (Exception ex)
        {
            _output.WriteLine($"Shutdown step did not finish cleanly: {ex.GetType().Name}");
        }
    }

    private void AssertLifecycleInOrder(List<ExternalJobOccurrenceMessage> events, int runCount)
    {
        events.Should().HaveCount(runCount * 2, "every run reports a start and an end");

        var starts = events.Where(e => e.EventType == ExternalOccurrenceEventType.Starting).ToList();
        var ends = events.Where(e => e.EventType == ExternalOccurrenceEventType.Completed).ToList();

        starts.Should().HaveCount(runCount);
        ends.Should().HaveCount(runCount);
        ends.Should().OnlyContain(e => e.Status == JobOccurrenceStatus.Completed);

        // Each run's start arrives before its end.
        foreach (var start in starts)
        {
            var end = events.FindIndex(e => e.EventType == ExternalOccurrenceEventType.Completed && e.CorrelationId == start.CorrelationId);

            end.Should().BeGreaterThan(events.IndexOf(start), "a run's end must not overtake its start");
        }

        // Runs arrive in the order they started.
        starts.Select(s => s.StartTime).Should().BeInAscendingOrder();
    }

    private async Task<List<ExternalJobOccurrenceMessage>> CollectOccurrenceEventsAsync(string externalJobId, int expectedCount, TimeSpan timeout)
    {
        var factory = new ConnectionFactory { HostName = GetRabbitMqHost(), Port = GetRabbitMqPort(), UserName = "guest", Password = "guest" };

        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();

        var result = new List<ExternalJobOccurrenceMessage>();
        var deadline = DateTime.UtcNow + timeout;

        while (result.Count < expectedCount && DateTime.UtcNow < deadline)
        {
            var message = await channel.BasicGetAsync(WorkerConstant.Queues.ExternalJobOccurrence, autoAck: true);

            if (message == null)
            {
                await Task.Delay(100);
                continue;
            }

            var e = JsonSerializer.Deserialize<ExternalJobOccurrenceMessage>(Encoding.UTF8.GetString(message.Body.ToArray()), _jsonOptions);

            if (e?.ExternalJobId == externalJobId)
                result.Add(e);
        }

        _output.WriteLine($"Received {result.Count} of {expectedCount} events for {externalJobId}");

        return result;
    }

    private async Task PurgeQueueAsync(string queueName)
    {
        var factory = new ConnectionFactory { HostName = GetRabbitMqHost(), Port = GetRabbitMqPort(), UserName = "guest", Password = "guest" };

        await using var connection = await factory.CreateConnectionAsync();
        await using var channel = await connection.CreateChannelAsync();

        await channel.QueueDeclareAsync(queue: queueName, durable: true, exclusive: false, autoDelete: false, arguments: null);
        await channel.QueuePurgeAsync(queueName);
    }

    #endregion
}
