using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Reflection;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.RabbitMQ;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.BackgroundServices;
using Milvaion.Infrastructure.Persistence;
using Milvaion.Infrastructure.Services;
using Milvaion.Infrastructure.Services.Redis;
using Milvaion.Infrastructure.Telemetry;
using Milvaion.IntegrationTests.TestBase;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.BackgroundServices;

/// <summary>
/// Integration tests for claim, retry and concurrency guarantees between scheduler components.
/// </summary>
[Collection(nameof(ServicesTestCollection))]
public class DispatchReliabilityTests(ServicesWebApplicationFactory factory, ITestOutputHelper output) : BackgroundServiceTestBase(factory, output)
{
    private sealed class FakePublisher(bool publishResult) : IRabbitMQPublisher
    {
        public System.Collections.Concurrent.ConcurrentBag<(Guid JobId, Guid OccurrenceId)> Published { get; } = [];

        public Task<bool> PublishJobAsync(ScheduledJob job, Guid occurrenceId, CancellationToken cancellationToken = default)
        {
            Published.Add((job.Id, occurrenceId));

            return Task.FromResult(publishResult);
        }

        public Task<int> PublishBatchAsync(Dictionary<ScheduledJob, Guid> jobsWithCorrelation, CancellationToken cancellationToken = default) => Task.FromResult(0);

        public Task<uint> GetQueueMessageCountAsync(string routingPattern, CancellationToken cancellationToken = default) => Task.FromResult(0u);
    }

    /// <summary>
    /// Publishes like a broker that answers while the dispatcher is being stopped.
    /// </summary>
    private sealed class StoppingPublisher(bool publishAfterStop, int parallelPublishes) : IRabbitMQPublisher
    {
        private int _started;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public System.Collections.Concurrent.ConcurrentBag<Guid> Published { get; } = [];

        public async Task<bool> PublishJobAsync(ScheduledJob job, Guid occurrenceId, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _started) == parallelPublishes)
                Started.TrySetResult();

            // The stop arrives while the message is on its way.
            var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var registration = cancellationToken.Register(() => stopped.TrySetResult());
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);

            if (!publishAfterStop)
                cancellationToken.ThrowIfCancellationRequested();

            Published.Add(job.Id);

            return true;
        }

        public Task<int> PublishBatchAsync(Dictionary<ScheduledJob, Guid> jobsWithCorrelation, CancellationToken cancellationToken = default) => Task.FromResult(0);

        public Task<uint> GetQueueMessageCountAsync(string routingPattern, CancellationToken cancellationToken = default) => Task.FromResult(0u);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Shutdown_DuringPublish_ShouldRecordWhatWasPublished_AndKeepTheRestForRetry(bool publishAfterStop)
    {
        // Arrange: more one-time jobs than publishes run in parallel, so some have not started when the stop arrives.
        await InitializeAsync();

        var scheduler = _serviceProvider.GetRequiredService<ISchedulerStore>();
        var jobs = new List<ScheduledJob>();

        for (var i = 0; i < 6; i++)
        {
            var job = await SeedScheduledJobAsync($"StopJob{i}_{Guid.CreateVersion7():N}", executeAt: DateTime.UtcNow.AddMinutes(-1));

            await scheduler.CacheJobDetailsAsync(job, TimeSpan.FromHours(1));
            jobs.Add(job);
        }

        foreach (var job in jobs)
            await scheduler.AddToScheduledSetAsync(job.Id, job.ExecuteAt);

        var publisher = new StoppingPublisher(publishAfterStop, parallelPublishes: 4);
        var dispatcher = CreateDispatcher(publisher);

        // Act
        await dispatcher.StartAsync(CancellationToken.None);
        await publisher.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await dispatcher.StopAsync(CancellationToken.None);

        // Assert
        var ids = jobs.Select(j => j.Id).ToList();
        var occurrences = await GetDbContext().JobOccurrences.AsNoTracking().Where(o => ids.Contains(o.JobId)).ToListAsync();
        var stamped = await GetDbContext().ScheduledJobs.AsNoTracking().Where(j => ids.Contains(j.Id) && j.CompletedAt != null).Select(j => j.Id).ToListAsync();

        publisher.Published.Should().HaveCount(publishAfterStop ? 4 : 0, "four publishes run in parallel");
        stamped.Should().BeEquivalentTo(publisher.Published, "a published one-time job must not run again after the restart, and an unpublished one must");

        foreach (var occurrence in occurrences)
        {
            occurrence.Status.Should().Be(JobOccurrenceStatus.Queued);

            if (publisher.Published.Contains(occurrence.JobId))
                occurrence.NextDispatchRetryAt.Should().BeNull();
            else
                occurrence.NextDispatchRetryAt.Should().NotBeNull("the next dispatcher sends it");
        }

        occurrences.Should().HaveCount(jobs.Count);
    }

    [Fact]
    public async Task Stop_BetweenPolls_ShouldEndTheLoopWithoutAnException()
    {
        // Arrange
        await InitializeAsync();

        var dispatcher = CreateDispatcher();

        await dispatcher.StartAsync(CancellationToken.None);
        await Task.Delay(1500);

        // Act
        await dispatcher.StopAsync(CancellationToken.None);

        // Assert: an exception here would stop the host when only this service is stopped.
        dispatcher.ExecuteTask.Status.Should().Be(TaskStatus.RanToCompletion);
    }

    [Fact]
    public async Task Shutdown_DuringARetryPublish_ShouldRecordIt()
    {
        // Arrange
        await InitializeAsync();

        var job = await SeedScheduledJobAsync($"StopRetry_{Guid.CreateVersion7():N}");
        var occurrence = await SeedJobOccurrenceAsync(job.Id, status: JobOccurrenceStatus.Queued);

        await GetDbContext().JobOccurrences.Where(o => o.Id == occurrence.Id)
                            .ExecuteUpdateAsync(s => s.SetProperty(o => o.NextDispatchRetryAt, DateTime.UtcNow.AddSeconds(-1))
                                                      .SetProperty(o => o.DispatchRetryCount, 1));

        var publisher = new StoppingPublisher(publishAfterStop: true, parallelPublishes: 1);
        var dispatcher = CreateDispatcher(publisher);

        // Act
        await dispatcher.StartAsync(CancellationToken.None);
        await publisher.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await dispatcher.StopAsync(CancellationToken.None);

        // Assert
        (await GetOccurrenceAsync(occurrence.Id)).NextDispatchRetryAt.Should().BeNull("it would be published again");
        (await GetDbContext().ScheduledJobs.AsNoTracking().FirstAsync(j => j.Id == job.Id)).CompletedAt.Should().NotBeNull();
    }

    private JobDispatcherService CreateDispatcher(IRabbitMQPublisher publisher = null, ISchedulerStore scheduler = null) => new(
        _serviceProvider,
        scheduler ?? _serviceProvider.GetRequiredService<ISchedulerStore>(),
        _serviceProvider.GetRequiredService<ILockService>(),
        _serviceProvider.GetRequiredService<IWorkerStore>(),
        _serviceProvider.GetRequiredService<IStatsStore>(),
        publisher ?? _serviceProvider.GetRequiredService<IRabbitMQPublisher>(),
        _serviceProvider.GetRequiredService<IAlertNotifier>(),
        Options.Create(new JobDispatcherOptions
        {
            Enabled = true,
            PollingIntervalSeconds = 1,
            BatchSize = 100,
            LockTtlSeconds = 30,
            EnableStartupRecovery = false
        }),
        _serviceProvider.GetRequiredService<IDispatcherControlService>(),
        _serviceProvider.GetRequiredService<ILoggerFactory>(),
        _serviceProvider.GetRequiredService<BackgroundServiceMetrics>());

    [Fact]
    public async Task TwoDispatchers_ShouldCreateOneOccurrence_ForOneDueSlot()
    {
        // Arrange
        await InitializeAsync();

        // Fires once a year, so a second occurrence can only come from a double dispatch.
        var job = await SeedScheduledJobAsync($"RaceJob_{Guid.CreateVersion7():N}", cronExpression: "0 0 0 1 1 *", executeAt: DateTime.UtcNow.AddMinutes(-1));

        var scheduler = _serviceProvider.GetRequiredService<ISchedulerStore>();

        await scheduler.AddToScheduledSetAsync(job.Id, job.ExecuteAt);
        await scheduler.CacheJobDetailsAsync(job, TimeSpan.FromHours(1));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        var first = CreateDispatcher();
        var second = CreateDispatcher();

        // Act
        await Task.WhenAll(first.StartAsync(cts.Token), second.StartAsync(cts.Token));

        await WaitForConditionAsync(async () => await GetDbContext().JobOccurrences.AsNoTracking().AnyAsync(o => o.JobId == job.Id, cts.Token),
                                    TimeSpan.FromSeconds(15),
                                    TimeSpan.FromMilliseconds(200),
                                    cts.Token);

        // Further polls of both instances must not add anything.
        await Task.Delay(TimeSpan.FromSeconds(3), cts.Token);

        await Task.WhenAll(first.StopAsync(cts.Token), second.StopAsync(cts.Token));

        // Assert
        var count = await GetDbContext().JobOccurrences.AsNoTracking().CountAsync(o => o.JobId == job.Id, cts.Token);

        count.Should().Be(1);
    }

    /// <summary>
    /// A scheduler store that, once, holds back the due list of its dispatcher until another dispatcher has sent the slot
    /// in that list and moved the job on. The held-back dispatcher then reads the job's next slot as its score.
    /// </summary>
    public class DueListHeldBackScheduler : DispatchProxy
    {
        public ISchedulerStore Inner { get; set; }
        public Func<List<Guid>, Task> BeforeDueListReturns { get; set; }

        protected override object Invoke(MethodInfo targetMethod, object[] args)
        {
            object result;

            try
            {
                result = targetMethod.Invoke(Inner, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                throw ex.InnerException;
            }

            return targetMethod.Name == nameof(ISchedulerStore.GetDueJobsAsync) ? HoldBackAsync((Task<List<Guid>>)result) : result;
        }

        private async Task<List<Guid>> HoldBackAsync(Task<List<Guid>> dueList)
        {
            var ids = await dueList;
            var gate = BeforeDueListReturns;

            if (gate is not null && ids.Count > 0)
            {
                BeforeDueListReturns = null;
                await gate(ids);
            }

            return ids;
        }
    }

    [Fact]
    public async Task SecondDispatcher_ShouldNotFireTheNextSlot_WhenTheFirstAdvancedTheJobBetweenItsReads()
    {
        // Arrange
        await InitializeAsync();

        // Due now, next run a year away: a second occurrence can only be the next slot fired early.
        var job = await SeedScheduledJobAsync($"NextSlotRaceJob_{Guid.CreateVersion7():N}", cronExpression: "0 0 0 1 1 *", executeAt: DateTime.UtcNow.AddMinutes(-1));

        var scheduler = _serviceProvider.GetRequiredService<ISchedulerStore>();
        var locks = _serviceProvider.GetRequiredService<ILockService>();

        await scheduler.AddToScheduledSetAsync(job.Id, job.ExecuteAt);
        await scheduler.CacheJobDetailsAsync(job, TimeSpan.FromHours(1));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        var first = CreateDispatcher();

        var heldBack = DispatchProxy.Create<ISchedulerStore, DueListHeldBackScheduler>();
        var proxy = (DueListHeldBackScheduler)(object)heldBack;

        proxy.Inner = scheduler;
        proxy.BeforeDueListReturns = async ids =>
        {
            if (!ids.Contains(job.Id))
                return;

            // The first dispatcher sends the slot this list was read for, moves the job on and lets go of its lock.
            await first.StartAsync(cts.Token);

            await WaitForConditionAsync(async () => await scheduler.GetScheduledTimeAsync(job.Id, cts.Token) > DateTime.UtcNow && !await locks.IsLockedAsync(job.Id, cts.Token),
                                        TimeSpan.FromSeconds(15),
                                        TimeSpan.FromMilliseconds(50),
                                        cts.Token);

            await first.StopAsync(cts.Token);
        };

        var second = CreateDispatcher(scheduler: heldBack);

        // Act
        await second.StartAsync(cts.Token);

        await WaitForConditionAsync(() => Task.FromResult(proxy.BeforeDueListReturns is null), TimeSpan.FromSeconds(15), TimeSpan.FromMilliseconds(100), cts.Token);

        // Further polls must not add anything either.
        await Task.Delay(TimeSpan.FromSeconds(3), cts.Token);

        await second.StopAsync(cts.Token);

        // Assert
        var occurrences = await GetDbContext().JobOccurrences.AsNoTracking().Where(o => o.JobId == job.Id).ToListAsync(cts.Token);

        occurrences.Should().ContainSingle("the second dispatcher read the job's next slot, which is a year away");
        (await scheduler.GetScheduledTimeAsync(job.Id, cts.Token)).Should().BeAfter(DateTime.UtcNow.AddDays(1), "the job stays on its next slot");
    }

    [Fact]
    public async Task PublishFailure_ShouldStayQueuedForRetry_WithoutCreatingMoreOccurrences()
    {
        // Arrange
        await InitializeAsync();

        var job = await SeedScheduledJobAsync($"UnroutableJob_{Guid.CreateVersion7():N}", cronExpression: "0 0 0 1 1 *", executeAt: DateTime.UtcNow.AddMinutes(-1));

        var failingPublisher = new FakePublisher(publishResult: false);

        var scheduler = _serviceProvider.GetRequiredService<ISchedulerStore>();

        await scheduler.AddToScheduledSetAsync(job.Id, job.ExecuteAt);
        await scheduler.CacheJobDetailsAsync(job, TimeSpan.FromHours(1));

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        var dispatcher = CreateDispatcher(failingPublisher);

        // Act
        await dispatcher.StartAsync(cts.Token);

        await WaitForConditionAsync(async () => await GetDbContext().JobOccurrences.AsNoTracking().AnyAsync(o => o.JobId == job.Id && o.NextDispatchRetryAt != null, cts.Token),
                                    TimeSpan.FromSeconds(15),
                                    TimeSpan.FromMilliseconds(200),
                                    cts.Token);

        await Task.Delay(TimeSpan.FromSeconds(3), cts.Token);

        await dispatcher.StopAsync(cts.Token);

        // Assert
        var occurrences = await GetDbContext().JobOccurrences.AsNoTracking().Where(o => o.JobId == job.Id).ToListAsync(cts.Token);

        occurrences.Should().ContainSingle("the schedule moves on, and the retry re-sends the same occurrence");
        occurrences[0].Status.Should().Be(JobOccurrenceStatus.Queued);
        occurrences[0].DispatchRetryCount.Should().Be(1);
        occurrences[0].NextDispatchRetryAt.Should().NotBeNull();

        var score = await scheduler.GetScheduledTimeAsync(job.Id, cts.Token);

        score.Should().BeAfter(DateTime.UtcNow);
    }

    [Fact]
    public async Task DueRetry_ShouldRepublishAndClearRetryState_EvenWithoutDueJobs()
    {
        // Arrange
        await InitializeAsync();

        var job = await SeedScheduledJobAsync($"RetryJob_{Guid.CreateVersion7():N}");
        var occurrence = await SeedJobOccurrenceAsync(job.Id, status: JobOccurrenceStatus.Queued);

        var dbContext = GetDbContext();

        await dbContext.JobOccurrences.Where(o => o.Id == occurrence.Id)
                       .ExecuteUpdateAsync(s => s.SetProperty(o => o.NextDispatchRetryAt, DateTime.UtcNow.AddSeconds(-1))
                                                 .SetProperty(o => o.DispatchRetryCount, 1)
                                                 .SetProperty(o => o.Exception, "Failed to publish to RabbitMQ"));

        var publisher = new FakePublisher(publishResult: true);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));

        var dispatcher = CreateDispatcher(publisher);

        // Act
        await dispatcher.StartAsync(cts.Token);

        var cleared = await WaitForConditionAsync(async () => (await GetDbContext().JobOccurrences.AsNoTracking().FirstAsync(o => o.Id == occurrence.Id, cts.Token)).NextDispatchRetryAt == null,
                                                  TimeSpan.FromSeconds(15),
                                                  TimeSpan.FromMilliseconds(200),
                                                  cts.Token);

        await dispatcher.StopAsync(cts.Token);

        // Assert
        cleared.Should().BeTrue();

        var stored = await GetOccurrenceAsync(occurrence.Id);

        stored.Status.Should().Be(JobOccurrenceStatus.Queued);
        stored.Exception.Should().BeNull();

        var storedJob = await GetDbContext().ScheduledJobs.AsNoTracking().FirstAsync(j => j.Id == job.Id, cts.Token);

        storedJob.CompletedAt.Should().NotBeNull("a one-time job that was finally published must not be scheduled again after a restart");
    }

    [Fact]
    public async Task BulkUpdateGuarded_ShouldNotOverwriteRow_WhenGuardRejectsLockedState()
    {
        // Arrange
        await InitializeAsync();

        var job = await SeedScheduledJobAsync($"GuardJob_{Guid.CreateVersion7():N}");
        var completed = await SeedJobOccurrenceAsync(job.Id, status: JobOccurrenceStatus.Completed);
        var running = await SeedJobOccurrenceAsync(job.Id, status: JobOccurrenceStatus.Queued);

        var staleUpdates = new List<JobOccurrence>
        {
            new() { Id = completed.Id, JobId = job.Id, CorrelationId = completed.CorrelationId, Status = JobOccurrenceStatus.Running },
            new() { Id = running.Id, JobId = job.Id, CorrelationId = running.CorrelationId, Status = JobOccurrenceStatus.Running }
        };

        // Act
        var rejected = await GetDbContext().BulkUpdateGuardedAsync(staleUpdates,
                                                                   (_, row) => row.Status != JobOccurrenceStatus.Completed,
                                                                   bc => bc.PropertiesToIncludeOnUpdate = [nameof(JobOccurrence.Status)],
                                                                   CancellationToken.None);

        // Assert
        rejected.Should().ContainSingle().Which.Id.Should().Be(completed.Id);

        (await GetOccurrenceAsync(completed.Id)).Status.Should().Be(JobOccurrenceStatus.Completed);
        (await GetOccurrenceAsync(running.Id)).Status.Should().Be(JobOccurrenceStatus.Running);
    }

    [Fact]
    public async Task EmergencyStop_ShouldReachOtherInstances_AndClearOnResume()
    {
        // Arrange
        await InitializeAsync();

        DispatcherControlService CreateControl() => new(_serviceProvider.GetRequiredService<ILoggerFactory>(),
                                                        Options.Create(new JobDispatcherOptions { Enabled = true }),
                                                        _serviceProvider.GetRequiredService<IKeyValueStore>());

        var instanceA = CreateControl();
        var instanceB = CreateControl();

        // Act & Assert
        instanceA.Stop("maintenance", "tester");

        try
        {
            await instanceB.RefreshAsync();

            instanceB.IsEnabled.Should().BeFalse();
            instanceB.GetStopReason().Should().Contain("maintenance");
        }
        finally
        {
            instanceA.Resume("tester");
        }

        await instanceB.RefreshAsync();

        instanceB.IsEnabled.Should().BeTrue();
    }
}
