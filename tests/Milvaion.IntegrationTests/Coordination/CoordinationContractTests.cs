using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.IdentityProviders;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Identity;
using Milvaion.Infrastructure.Services.Postgres;
using Milvaion.Infrastructure.Services.Redis;
using Milvaion.IntegrationTests.Services;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Models;
using Npgsql;
using System.Collections.Concurrent;
using System.Text.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.Coordination;

/// <summary>
/// One API instance's view of the coordination store, on a connection of its own.
/// </summary>
public sealed record CoordinationInstance(ILockService Locks,
                                          ISchedulerStore Scheduler,
                                          IStatsStore Stats,
                                          IWorkerStore Workers,
                                          ICancellationBus Cancellations,
                                          IKeyValueStore KeyValues,
                                          ISignalBus Signals,
                                          Func<ValueTask> Dispose);

/// <summary>
/// What every coordination store must do. Runs once per implementation.
/// </summary>
public abstract class CoordinationContractTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : RedisServiceTestBase(factory, output)
{
    private readonly List<CoordinationInstance> _instances = [];

    protected abstract CoordinationInstance CreateInstance();

    protected ILoggerFactory LoggerFactory => _serviceProvider.GetRequiredService<ILoggerFactory>();

    public override async Task InitializeAsync()
    {
        await base.InitializeAsync();
        await FlushRedisAsync();
    }

    public override async Task DisposeAsync()
    {
        foreach (var instance in _instances)
            await instance.Dispose();

        await base.DisposeAsync();
    }

    private CoordinationInstance New()
    {
        var instance = CreateInstance();

        _instances.Add(instance);

        return instance;
    }

    private List<CoordinationInstance> NewMany(int count) => [.. Enumerable.Range(0, count).Select(_ => New())];

    [Fact]
    public async Task Lock_HasOneOwner_WhenSeveralConnectionsCompete()
    {
        var instances = NewMany(8);
        var jobId = Guid.CreateVersion7();

        var results = await Task.WhenAll(instances.SelectMany((x, i) => Enumerable.Range(0, 10).Select(n => x.Locks.TryAcquireLockAsync(jobId, $"w{i}-{n}", TimeSpan.FromSeconds(30)))));

        results.Count(r => r).Should().Be(1);
    }

    [Fact]
    public async Task Lock_CanBeTakenByOneOther_AfterItExpires()
    {
        var instances = NewMany(4);
        var jobId = Guid.CreateVersion7();

        (await instances[0].Locks.TryAcquireLockAsync(jobId, "crashed", TimeSpan.FromSeconds(1))).Should().BeTrue();
        (await instances[1].Locks.TryAcquireLockAsync(jobId, "early", TimeSpan.FromSeconds(30))).Should().BeFalse();

        await Task.Delay(1500);

        (await instances[0].Locks.IsLockedAsync(jobId)).Should().BeFalse();
        (await instances[0].Locks.GetLockOwnerAsync(jobId)).Should().BeNull();
        (await instances[0].Locks.ExtendLockAsync(jobId, "crashed", TimeSpan.FromSeconds(30))).Should().BeFalse();
        (await instances[0].Locks.ReleaseLockAsync(jobId, "crashed")).Should().BeFalse();

        var results = await Task.WhenAll(instances.Select((x, i) => x.Locks.TryAcquireLockAsync(jobId, $"w{i}", TimeSpan.FromSeconds(30))));

        results.Count(r => r).Should().Be(1);
    }

    [Fact]
    public async Task Lock_IsReleasedAndExtendedByItsOwnerOnly()
    {
        var x = New();
        var jobId = Guid.CreateVersion7();

        await x.Locks.TryAcquireLockAsync(jobId, "a", TimeSpan.FromSeconds(2));

        (await x.Locks.ReleaseLockAsync(jobId, "b")).Should().BeFalse();
        (await x.Locks.ExtendLockAsync(jobId, "b", TimeSpan.FromSeconds(60))).Should().BeFalse();
        (await x.Locks.ExtendLockAsync(jobId, "a", TimeSpan.FromSeconds(60))).Should().BeTrue();

        await Task.Delay(2500);

        (await x.Locks.GetLockOwnerAsync(jobId)).Should().Be("a");
        (await x.Locks.ReleaseLockAsync(jobId, "a")).Should().BeTrue();
        (await x.Locks.IsLockedAsync(jobId)).Should().BeFalse();
    }

    [Fact]
    public async Task BulkLocks_AreEachGivenOnce_WhenOverlappingSetsCompete()
    {
        var instances = NewMany(4);
        var ids = Enumerable.Range(0, 200).Select(_ => Guid.CreateVersion7()).ToList();

        var results = await Task.WhenAll(instances.Select((x, i) => x.Locks.TryAcquireLocksBulkAsync([.. ids.OrderBy(_ => Random.Shared.Next())], $"w{i}", TimeSpan.FromSeconds(30))));

        foreach (var id in ids)
            results.Count(r => r[id]).Should().Be(1);

        var released = await Task.WhenAll(instances.Select((x, i) => x.Locks.ReleaseLocksBulkAsync([.. ids.OrderBy(_ => Random.Shared.Next())], $"w{i}")));

        released.Sum().Should().Be(ids.Count);
    }

    [Fact]
    public async Task NamedLock_HasOneOwner_AndExpires()
    {
        var instances = NewMany(5);

        var results = await Task.WhenAll(instances.Select((x, i) => x.Locks.TryAcquireNamedLockAsync("contract", $"w{i}", TimeSpan.FromSeconds(1))));

        results.Count(r => r).Should().Be(1);

        var owner = $"w{Array.IndexOf(results, true)}";

        (await instances[0].Locks.ExtendNamedLockAsync("contract", "other", TimeSpan.FromSeconds(5))).Should().BeFalse();
        (await instances[0].Locks.ExtendNamedLockAsync("contract", owner, TimeSpan.FromSeconds(1))).Should().BeTrue();

        await Task.Delay(1500);

        (await instances[0].Locks.TryAcquireNamedLockAsync("contract", "next", TimeSpan.FromSeconds(5))).Should().BeTrue();
        (await instances[0].Locks.ReleaseNamedLockAsync("contract", "next")).Should().BeTrue();
    }

    [Fact]
    public async Task Schedule_ReturnsDueJobsInOrder()
    {
        var x = New();
        var now = DateTime.UtcNow;
        var late = Guid.CreateVersion7();
        var later = Guid.CreateVersion7();
        var future = Guid.CreateVersion7();

        (await x.Scheduler.AddToScheduledSetAsync(later, now.AddSeconds(-10))).Should().BeTrue();
        (await x.Scheduler.AddToScheduledSetAsync(late, now.AddSeconds(-60))).Should().BeTrue();
        (await x.Scheduler.AddToScheduledSetAsync(future, now.AddMinutes(5))).Should().BeTrue();
        (await x.Scheduler.AddToScheduledSetAsync(future, now.AddMinutes(10))).Should().BeFalse("it is already scheduled");

        (await x.Scheduler.GetDueJobsAsync(now)).Should().Equal(late, later);
        (await x.Scheduler.GetDueJobsAsync(now, 1)).Should().Equal(late);
        (await x.Scheduler.GetScheduledJobsInRangeAsync(now)).Select(p => p.Key).Should().Equal(future);
        (await x.Scheduler.GetScheduledTimeAsync(future)).Should().BeCloseTo(now.AddMinutes(10), TimeSpan.FromSeconds(1));
        (await x.Scheduler.GetScheduledTimeAsync(Guid.CreateVersion7())).Should().BeNull();
        (await x.Scheduler.UpdateScheduleAsync(future, now.AddSeconds(-1))).Should().BeTrue();
        (await x.Scheduler.GetScheduledJobsCountAsync()).Should().Be(3);
        (await x.Scheduler.RemoveFromScheduledSetAsync(late)).Should().BeTrue();
        (await x.Scheduler.RemoveFromScheduledSetAsync(late)).Should().BeFalse();
        (await x.Scheduler.RemoveFromScheduledSetBulkAsync([late, later, future])).Should().Be(2);
    }

    [Fact]
    public async Task Schedule_RemovesAJobOnce_WhenSeveralConnectionsCompete()
    {
        var instances = NewMany(6);
        var ids = Enumerable.Range(0, 50).Select(_ => Guid.CreateVersion7()).ToList();

        foreach (var id in ids)
            await instances[0].Scheduler.AddToScheduledSetAsync(id, DateTime.UtcNow);

        var removed = await Task.WhenAll(instances.Select(x => x.Scheduler.RemoveFromScheduledSetBulkAsync(ids.OrderBy(_ => Random.Shared.Next()).ToList())));

        removed.Sum().Should().Be(ids.Count);
    }

    [Fact]
    public async Task DispatcherPoll_RecordsTheGapOnce()
    {
        var instances = NewMany(4);
        var start = DateTime.UtcNow;
        var threshold = TimeSpan.FromSeconds(30);

        (await instances[0].Scheduler.RecordDispatcherPollAsync(start, threshold)).Should().BeNull();

        var outages = await Task.WhenAll(instances.Select(x => x.Scheduler.RecordDispatcherPollAsync(start.AddMinutes(5), threshold)));

        outages.Should().OnlyContain(o => o != null);
        outages.Distinct().Should().HaveCount(1);
    }

    [Fact]
    public async Task JobCache_RoundTrips_Updates_AndExpires()
    {
        var x = New();
        var job = new ScheduledJob
        {
            Id = Guid.CreateVersion7(),
            DisplayName = "Contract",
            JobNameInWorker = "ContractJob",
            JobData = """{"a":"ı\"x"}""",
            WorkerId = "contract-worker",
            IsActive = true,
            ExecuteAt = DateTime.UtcNow,
            IsExternal = true,
            ExternalJobId = "Group.Job"
        };

        (await x.Scheduler.CacheJobDetailsAsync(job, TimeSpan.FromSeconds(2))).Should().BeTrue();

        var cached = await x.Scheduler.GetCachedJobAsync(job.Id);

        cached.JobData.Should().Be(job.JobData);
        cached.WorkerId.Should().Be(job.WorkerId);
        (await x.Scheduler.GetJobIdByExternalIdAsync("Group.Job")).Should().Be(job.Id);
        (await x.Scheduler.UpdateCachedJobFieldsAsync(job.Id, new() { ["IsActive"] = false, ["DisplayName"] = "Changed" })).Should().BeTrue();

        cached = await x.Scheduler.GetCachedJobAsync(job.Id);
        cached.IsActive.Should().BeFalse();
        cached.DisplayName.Should().Be("Changed");

        await Task.Delay(2500);

        (await x.Scheduler.GetCachedJobAsync(job.Id)).Should().BeNull();
        (await x.Scheduler.UpdateCachedJobFieldsAsync(job.Id, new() { ["IsActive"] = true })).Should().BeFalse();
        (await x.Scheduler.RemoveCachedJobsBulkAsync([job.Id])).Should().Be(0);
    }

    [Fact]
    public async Task ExternalMappings_AreOverwritten_AndMissingOnesLeftOut()
    {
        var x = New();
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();

        await x.Scheduler.SetExternalJobIdMappingAsync("e1", first);
        await x.Scheduler.SetExternalJobIdMappingsBulkAsync(new() { ["e1"] = second, ["e2"] = first, [""] = first });

        (await x.Scheduler.GetJobIdsByExternalIdsBulkAsync(["e1", "e2", "e3", ""])).Should().BeEquivalentTo(new Dictionary<string, Guid> { ["e1"] = second, ["e2"] = first });
    }

    [Fact]
    public async Task RunningJob_IsMarkedOnce_WhenSeveralConnectionsCompete()
    {
        var instances = NewMany(8);
        var jobId = Guid.CreateVersion7();

        var results = await Task.WhenAll(instances.Select(x => x.Scheduler.TryMarkJobAsRunningAsync(jobId, Guid.CreateVersion7())));

        results.Count(r => r).Should().Be(1);
        (await instances[0].Scheduler.IsJobRunningAsync(jobId)).Should().BeTrue();
        (await instances[0].Scheduler.GetRunningJobIdsAsync([jobId, Guid.CreateVersion7()])).Should().BeEquivalentTo([jobId]);
        (await instances[0].Scheduler.GetAllRunningJobIdsAsync()).Should().BeEquivalentTo([jobId]);
        (await instances[1].Scheduler.MarkJobAsCompletedAsync(jobId)).Should().BeTrue();
        (await instances[0].Scheduler.TryMarkJobAsRunningAsync(jobId, Guid.CreateVersion7())).Should().BeTrue();
    }

    [Fact]
    public async Task RunningJobs_OfAWorker_AreRemovedThroughTheJobCache()
    {
        var x = New();
        var mine = new ScheduledJob { Id = Guid.CreateVersion7(), JobNameInWorker = "J", WorkerId = "w1", ExecuteAt = DateTime.UtcNow };
        var other = new ScheduledJob { Id = Guid.CreateVersion7(), JobNameInWorker = "J", WorkerId = "w2", ExecuteAt = DateTime.UtcNow };

        foreach (var job in new[] { mine, other })
        {
            await x.Scheduler.CacheJobDetailsAsync(job);
            await x.Scheduler.MarkJobAsRunningAsync(job.Id, Guid.CreateVersion7());
        }

        (await x.Scheduler.RemoveAllRunningJobsForWorkerAsync("w1")).Should().Be(1);
        (await x.Scheduler.GetAllRunningJobIdsAsync()).Should().BeEquivalentTo([other.Id]);
    }

    [Fact]
    public async Task Counters_LoseNothing_UnderConcurrentUpdates()
    {
        var instances = NewMany(4);

        await instances[0].Stats.ResetCountersAsync();
        await instances[0].Stats.IncrementStatusCounterAsync(JobOccurrenceStatus.Queued, 200);

        // Opposite transitions at the same time, the shape that deadlocks when rows are locked in different orders.
        await Task.WhenAll(Enumerable.Range(0, 200).SelectMany(i => new[]
        {
            instances[i % 4].Stats.UpdateStatusCountersAsync(JobOccurrenceStatus.Queued, JobOccurrenceStatus.Running),
            instances[(i + 1) % 4].Stats.IncrementTotalOccurrencesAsync()
        }));

        var statistics = await instances[0].Stats.GetStatisticsAsync();

        statistics["Queued"].Should().Be(0);
        statistics["Running"].Should().Be(200);
        statistics["Total"].Should().Be(200);

        await Task.WhenAll(Enumerable.Range(0, 100).SelectMany(i => new[]
        {
            instances[i % 4].Stats.UpdateStatusCountersAsync(JobOccurrenceStatus.Running, JobOccurrenceStatus.Queued),
            instances[(i + 1) % 4].Stats.UpdateStatusCountersAsync(JobOccurrenceStatus.Queued, JobOccurrenceStatus.Running)
        }));

        await instances[0].Stats.DecrementStatusCounterAsync(JobOccurrenceStatus.Failed);

        (await instances[0].Stats.GetStatisticsAsync())["Failed"].Should().Be(0);
    }

    [Fact]
    public async Task Stats_TrackDurationsAndExecutions()
    {
        var x = New();

        await x.Stats.ResetCountersAsync();

        (await x.Stats.GetAverageDurationAsync()).Should().BeNull();

        await x.Stats.TrackDurationAsync(100);
        await x.Stats.TrackDurationAsync(300);
        await x.Stats.TrackExecutionsAsync([Guid.CreateVersion7(), Guid.CreateVersion7()]);

        (await x.Stats.GetAverageDurationAsync()).Should().Be(200);
        (await x.Stats.GetExecutionsPerMinuteAsync()).Should().Be(2);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stats_SyncFromDatabase_CountsRareOutcomes(bool analysed)
    {
        var x = New();
        var job = new ScheduledJob { Id = Guid.CreateVersion7(), DisplayName = "Stats", JobNameInWorker = "Stats", WorkerId = "w", ExecuteAt = DateTime.UtcNow };

        await using (var db = GetDbContext())
        {
            // A table that was never analysed has no statistics at all.
            await db.Database.ExecuteSqlRawAsync("TRUNCATE \"JobOccurrences\" CASCADE");

            db.ScheduledJobs.Add(job);

            JobOccurrenceStatus[] statuses =
            [
                .. Enumerable.Repeat(JobOccurrenceStatus.Completed, 40),
                JobOccurrenceStatus.Failed, JobOccurrenceStatus.Cancelled, JobOccurrenceStatus.TimedOut, JobOccurrenceStatus.Unknown,
                JobOccurrenceStatus.Skipped, JobOccurrenceStatus.Queued, JobOccurrenceStatus.Running
            ];

            db.JobOccurrences.AddRange(statuses.Select(status => new JobOccurrence
            {
                Id = Guid.CreateVersion7(),
                JobId = job.Id,
                JobName = "Stats",
                CorrelationId = Guid.CreateVersion7(),
                Status = status,
                CreatedAt = DateTime.UtcNow
            }));

            await db.SaveChangesAsync();

            // Statuses that occur once are too rare for the most common values of the statistics.
            if (analysed)
            {
                await db.Database.ExecuteSqlRawAsync("ANALYZE \"JobOccurrences\"");

                // Statistics lag behind: what happened after the last ANALYZE is counted too.
                db.JobOccurrences.AddRange(new[] { JobOccurrenceStatus.Completed, JobOccurrenceStatus.Failed }.Select(status => new JobOccurrence
                {
                    Id = Guid.CreateVersion7(),
                    JobId = job.Id,
                    JobName = "Stats",
                    CorrelationId = Guid.CreateVersion7(),
                    Status = status,
                    CreatedAt = DateTime.UtcNow
                }));

                await db.SaveChangesAsync();
            }
        }

        await x.Stats.ResetCountersAsync();

        await using (var db = GetDbContext())
            await x.Stats.SyncCountersFromDatabaseAsync(db);

        var statistics = await x.Stats.GetStatisticsAsync();

        statistics["Total"].Should().Be(analysed ? 49 : 47);
        statistics["Completed"].Should().Be(analysed ? 41 : 40);
        statistics["Failed"].Should().Be(analysed ? 2 : 1);
        statistics["Cancelled"].Should().Be(1);
        statistics["TimedOut"].Should().Be(1);
        statistics["Unknown"].Should().Be(1);
        statistics["Queued"].Should().Be(1);
        statistics["Running"].Should().Be(1);
    }

    [Fact]
    public async Task Workers_RegisterHeartbeatAndReportCapacity()
    {
        var x = New();
        var other = New();
        var registration = Registration("w1", "w1-a");

        (await x.Workers.RegisterWorkerAsync(registration)).Should().BeTrue();
        (await x.Workers.RegisterWorkerAsync(Registration("w1", "w1-b"))).Should().BeTrue();
        (await x.Workers.UpdateHeartbeatAsync("w1", "unknown", 1)).Should().BeFalse();
        (await x.Workers.BulkUpdateHeartbeatsAsync([("w1", "w1-a", 2, 10, 1.5, DateTime.UtcNow), ("w1", "w1-b", 3, 20, 2.5, DateTime.UtcNow)])).Should().Be(2);

        var worker = await other.Workers.GetWorkerAsync("w1");

        worker.Instances.Should().HaveCount(2);
        worker.CurrentJobs.Should().Be(5);
        worker.JobNames.Should().Equal("SendEmailJob");
        (await other.Workers.IsWorkerActiveAsync("w1")).Should().BeTrue();
        (await other.Workers.GetAllWorkersAsync()).Should().ContainSingle();
        (await other.Workers.GetWorkerCapacityAsync("w1")).Should().Be((5, (int?)10));

        await x.Workers.BatchUpdateConsumerJobCountsAsync(new() { ["w1:w1-a:SendEmailJob"] = 9, ["w1:w1-b:SendEmailJob"] = -4 });

        (await other.Workers.GetConsumerCapacityAsync("w1", "SendEmailJob")).Should().Be((2, (int?)4), "a count is capped by the heartbeat and never negative");

        await x.Workers.RemoveWorkerInstanceAsync("w1", "w1-a");
        (await other.Workers.GetWorkerAsync("w1")).Instances.Should().ContainSingle();

        await x.Workers.RemoveWorkerAsync("w1");
        (await other.Workers.GetWorkerAsync("w1")).Should().BeNull();
    }

    [Fact]
    public async Task Worker_IsBroughtBackByAHeartbeat_AfterItsInstanceWasRemoved()
    {
        var x = New();

        await x.Workers.RegisterWorkerAsync(Registration("w1", "w1-a"));
        await x.Workers.RemoveWorkerInstanceAsync("w1", "w1-a");

        (await x.Workers.GetWorkerAsync("w1")).Should().BeNull();

        await x.Workers.BulkUpdateHeartbeatsAsync([("w1", "w1-a", 1, 0, 0, DateTime.UtcNow)]);

        (await x.Workers.GetWorkerAsync("w1")).JobNames.Should().Equal("SendEmailJob");
    }

    [Fact]
    public async Task ConsumerCount_NeverGoesBelowZero_UnderContention()
    {
        var instances = NewMany(4);

        await instances[0].Workers.RegisterWorkerAsync(Registration("w1", "w1-a"));
        await Task.WhenAll(Enumerable.Range(0, 40).Select(i => instances[i % 4].Workers.IncrementConsumerJobCountAsync("w1", "SendEmailJob")));

        (await instances[0].Workers.GetConsumerCapacityAsync("w1", "SendEmailJob")).CurrentJobs.Should().Be(40);

        for (var i = 0; i < 41; i++)
            await instances[0].Workers.DecrementConsumerJobCountAsync("w1", "SendEmailJob");

        (await instances[0].Workers.GetConsumerCapacityAsync("w1", "SendEmailJob")).CurrentJobs.Should().Be(0);
    }

    [Fact]
    public async Task KeyValues_SetOnce_Expire_AndDelete()
    {
        var instances = NewMany(6);

        var claims = await Task.WhenAll(instances.Select((x, i) => x.KeyValues.TrySetAsync("once", $"v{i}", TimeSpan.FromSeconds(1))));

        claims.Count(c => c).Should().Be(1);

        await Task.Delay(1500);

        (await instances[0].KeyValues.GetAsync("once")).Should().BeNull();
        (await instances[0].KeyValues.DeleteAsync("once")).Should().BeFalse();
        (await instances[0].KeyValues.TrySetAsync("once", "again", TimeSpan.FromSeconds(30))).Should().BeTrue();
        (await instances[1].KeyValues.DeleteIfEqualsAsync("once", "other")).Should().BeFalse();
        (await instances[1].KeyValues.DeleteIfEqualsAsync("once", "again")).Should().BeTrue();

        await instances[0].KeyValues.SetAsync("forever", "1");
        (await instances[1].KeyValues.TrySetAsync("forever", "2", TimeSpan.FromSeconds(1))).Should().BeFalse();
        (await instances[1].KeyValues.DeleteAsync("forever")).Should().BeTrue();
    }

    [Fact]
    public async Task Signals_ReachEveryInstance_UntilTheSubscriptionEnds()
    {
        var instances = NewMany(3);
        var received = new ConcurrentBag<string>();
        var subscriptions = new List<IAsyncDisposable>();

        for (var i = 0; i < instances.Count; i++)
        {
            var index = i;

            subscriptions.Add(await instances[i].Signals.SubscribeAsync("milvaion:contract", payload => received.Add($"{index}:{payload}")));
        }

        await instances[0].Signals.PublishAsync("milvaion:contract", "hello");
        await WaitUntilAsync(() => received.Count >= 3);

        received.Should().BeEquivalentTo(["0:hello", "1:hello", "2:hello"]);

        foreach (var subscription in subscriptions)
            await subscription.DisposeAsync();

        received.Clear();
        await instances[0].Signals.PublishAsync("milvaion:contract", "bye");
        await Task.Delay(1000);

        received.Should().BeEmpty();
    }

    [Fact]
    public async Task IdentityProviderChange_ReachesAnotherInstance()
    {
        IdentityProviderRegistry Registry(CoordinationInstance instance) => new(_serviceProvider.GetRequiredService<IServiceScopeFactory>(),
                                                                                new MilvaionConfig(),
                                                                                _serviceProvider.GetRequiredService<ISecretCipher>(),
                                                                                instance.Signals,
                                                                                LoggerFactory.CreateLogger<IdentityProviderRegistry>());

        var changing = Registry(New());
        var other = Registry(New());

        await changing.StartAsync(CancellationToken.None);
        await other.StartAsync(CancellationToken.None);

        (await other.GetAsync()).Providers.Should().NotContain(p => p.Name == "contract-oidc");

        var provider = new IdentityProvider { Id = Guid.CreateVersion7(), Type = ExternalProvider.Oidc, Name = "contract-oidc", NormalizedName = "CONTRACT-OIDC", Enabled = true, KeyId = string.Empty, EncryptedSettings = string.Empty };

        IdentityProviderSettings.Encrypt(_serviceProvider.GetRequiredService<ISecretCipher>(), provider, new OidcOptions { Authority = "https://idp.example.com", ClientId = "contract", Audience = "contract" });

        var db = GetDbContext();

        db.Add(provider);
        await db.SaveChangesAsync();

        // Still cached: the value itself is good for 30 seconds.
        (await other.GetAsync()).Providers.Should().NotContain(p => p.Name == "contract-oidc");

        await changing.InvalidateAsync();

        var seen = false;

        for (var i = 0; i < 100 && !seen; i++)
        {
            await Task.Delay(100);
            seen = (await other.GetAsync()).Providers.Any(p => p.Name == "contract-oidc");
        }

        seen.Should().BeTrue("the change is announced, not left to the 30 second expiry");
    }

    [Fact]
    public async Task Cancellation_ReachesAnotherInstance_UntilUnsubscribed()
    {
        var publisher = New();
        var listener = New();
        var received = new ConcurrentBag<Guid>();
        var jobId = Guid.CreateVersion7();

        await listener.Cancellations.SubscribeToCancellationsAsync(received.Add);
        await publisher.Cancellations.PublishCancellationAsync(jobId);
        await WaitUntilAsync(() => !received.IsEmpty);

        received.Should().Equal(jobId);

        await listener.Cancellations.UnsubscribeFromCancellationsAsync();
        await publisher.Cancellations.PublishCancellationAsync(Guid.CreateVersion7());
        await Task.Delay(1000);

        received.Should().ContainSingle();
    }

    protected static WorkerDiscoveryRequest Registration(string workerId, string instanceId) => new()
    {
        WorkerId = workerId,
        InstanceId = instanceId,
        DisplayName = "Contract worker",
        JobTypes = ["SendEmailJob"],
        MaxParallelJobs = 10,
        Metadata = JsonSerializer.Serialize(new WorkerMetadata { JobConfigs = [new JobConfigMetadata { JobType = "SendEmailJob", MaxParallelJobs = 4 }] })
    };

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
            await Task.Delay(100);
    }
}

[Collection(nameof(ServicesTestCollection))]
public class RedisCoordinationTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : CoordinationContractTests(factory, output)
{
    protected override CoordinationInstance CreateInstance()
    {
        // A prefix of its own keeps the host's dispatcher away from the keys under test.
        var configured = _serviceProvider.GetRequiredService<IOptions<RedisOptions>>().Value;
        var options = Options.Create(new RedisOptions { ConnectionString = configured.ConnectionString, Password = configured.Password, KeyPrefix = "contract:" });
        var breaker = _serviceProvider.GetRequiredService<IRedisCircuitBreaker>();
        var connection = new RedisConnectionService(options, LoggerFactory);

        return new CoordinationInstance(new RedisLockService(connection, options, breaker, LoggerFactory),
                                        new RedisSchedulerService(connection, options, breaker, LoggerFactory),
                                        new RedisStatsService(connection.Connection, breaker, options, LoggerFactory),
                                        new RedisWorkerService(connection.Connection, breaker, options, LoggerFactory),
                                        new RedisCancellationService(connection, options, breaker, LoggerFactory),
                                        new RedisKeyValueStore(connection.Connection, options),
                                        new RedisSignalBus(connection.Connection),
                                        connection.DisposeAsync);
    }
}

[Collection(nameof(ServicesTestCollection))]
public class PostgresCoordinationTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : CoordinationContractTests(factory, output)
{
    [Fact]
    public async Task ConsumerCount_KeepsEveryChange_WhenAConnectionIsNotFreeAtOnce()
    {
        // One connection, given up after a second: a moment without a free connection, as on a loaded machine.
        await using var dataSource = NpgsqlDataSource.Create($"{_factory.GetConnectionString()};Maximum Pool Size=1;Timeout=1");
        var store = new PostgresWorkerStore(dataSource, new PostgresOutageGuard(LoggerFactory), LoggerFactory);

        await store.RegisterWorkerAsync(Registration("w-pool", "w-pool-a"));

        var held = await dataSource.OpenConnectionAsync();
        var release = Task.Delay(1500).ContinueWith(_ => held.Dispose());

        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => store.IncrementConsumerJobCountAsync("w-pool", "SendEmailJob")));
        await release;

        (await store.GetConsumerCapacityAsync("w-pool", "SendEmailJob")).CurrentJobs.Should().Be(5, "a change is not lost because no connection was free for a moment");
    }

    protected override CoordinationInstance CreateInstance()
    {
        var dataSource = NpgsqlDataSource.Create($"{_factory.GetConnectionString()};Maximum Pool Size=10");
        var signals = new PostgresSignalBus(dataSource, LoggerFactory);
        var outage = new PostgresOutageGuard(LoggerFactory);

        return new CoordinationInstance(new PostgresLockService(dataSource, outage),
                                        new PostgresSchedulerStore(dataSource, outage, LoggerFactory),
                                        new PostgresStatsStore(dataSource, outage, LoggerFactory),
                                        new PostgresWorkerStore(dataSource, outage, LoggerFactory),
                                        new PostgresCancellationBus(signals, outage, LoggerFactory),
                                        new PostgresKeyValueStore(dataSource),
                                        signals,
                                        async () =>
                                        {
                                            await signals.DisposeAsync();
                                            await dataSource.DisposeAsync();
                                        });
    }
}
