using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Interfaces;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Infrastructure.BackgroundServices.Base;
using Milvaion.Infrastructure.Services.Triggers;
using System.Collections.Concurrent;

namespace Milvaion.Infrastructure.BackgroundServices;

/// <summary>
/// Runs the polling, mail, file, queue, database and WebSocket triggers. Flow triggers need no service: the status tracker and the workflow
/// engine start their runs when a job or workflow ends.
/// </summary>
/// <remarks>
/// <para>Any number of API instances may run it. A trigger is worked on by the instance that holds its lease, a claim in
/// the trigger's row taken with <c>FOR UPDATE SKIP LOCKED</c>: an instance takes the triggers that are due and nobody
/// holds, checks them and gives them back with the time they are due next. A queue trigger is held for as long as its
/// consumer runs; the lease is renewed every tick, so a stopped instance's queues are taken over once its leases expire.</para>
/// <para>State is written only by the holder of the lease, and each event is recorded before its run starts, so an event
/// starts one run even when two instances see it.</para>
/// </remarks>
public sealed class EventTriggerService(EventTriggerStore store,
                                        EventTriggerChecker checker,
                                        QueueTriggerRunner queueRunner,
                                        IOptions<EventTriggerOptions> options,
                                        TimeProvider timeProvider,
                                        ILoggerFactory loggerFactory,
                                        IMemoryStatsRegistry memoryStatsRegistry = null) : MemoryTrackedBackgroundService(loggerFactory, options.Value, memoryStatsRegistry)
{
    private static readonly WorkflowTriggerKind[] _checkedKinds = [WorkflowTriggerKind.Polling, WorkflowTriggerKind.Email, WorkflowTriggerKind.File];
    private static readonly WorkflowTriggerKind[] _queueKinds = [WorkflowTriggerKind.Queue, WorkflowTriggerKind.Database, WorkflowTriggerKind.WebSocket];
    private static readonly TimeSpan _queueRetry = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _pruneEvery = TimeSpan.FromHours(1);

    private readonly EventTriggerOptions _options = options.Value;
    private readonly ILogger _logger = loggerFactory.CreateLogger<EventTriggerService>();
    private readonly string _instanceId = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";
    private readonly ConcurrentDictionary<Guid, Task> _checks = new();
    private readonly ConcurrentDictionary<Guid, HeldQueue> _queues = new();
    private DateTime _lastPrune = DateTime.MinValue;

    private sealed record HeldQueue(WorkflowTriggerKind Kind, string Config, CancellationTokenSource Stop, Task Task);

    /// <inheritdoc/>
    protected override string ServiceName => "EventTriggers";

    private TimeSpan Lease => TimeSpan.FromSeconds(Math.Max(_options.LeaseSeconds, _options.TickSeconds * 3));

    /// <inheritdoc/>
    public override Task StartAsync(CancellationToken cancellationToken) => _options.Enabled ? base.StartAsync(cancellationToken) : Task.CompletedTask;

    /// <inheritdoc/>
    protected override async Task ExecuteWithMemoryTrackingAsync(CancellationToken stoppingToken)
    {
        var tick = TimeSpan.FromSeconds(Math.Max(1, _options.TickSeconds));

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await TickAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Event triggers could not be looked at");
                }

                TrackMemoryAfterIteration();

                await Task.Delay(tick, timeProvider, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
        finally
        {
            await StopAllAsync();
        }
    }

    private async Task TickAsync(CancellationToken stoppingToken)
    {
        await KeepQueuesAsync(stoppingToken);

        // Checks still running keep their trigger, so it is not taken twice by this instance.
        var free = Math.Max(1, _options.MaxConcurrentChecks) - _checks.Count;

        if (free > 0)
        {
            foreach (var trigger in await store.ClaimAsync(_checkedKinds, _instanceId, Lease, free, stoppingToken))
                StartCheck(trigger, stoppingToken);
        }

        var queueRoom = _options.MaxQueueTriggersPerInstance - _queues.Count;

        if (queueRoom > 0)
        {
            foreach (var trigger in await store.ClaimAsync(_queueKinds, _instanceId, Lease, queueRoom, stoppingToken))
                StartQueue(trigger, stoppingToken);
        }

        if (timeProvider.GetUtcNow().UtcDateTime - _lastPrune > _pruneEvery)
        {
            _lastPrune = timeProvider.GetUtcNow().UtcDateTime;

            var pruned = await store.PruneAsync(TimeSpan.FromDays(Math.Max(1, _options.EventRetentionDays)), stoppingToken);

            if (pruned > 0)
                _logger.LogDebug("Forgot {Count} old trigger events", pruned);
        }
    }

    private void StartCheck(WorkflowTrigger trigger, CancellationToken stoppingToken)
    {
        // Kept before it starts, so a check that ends at once is not kept after it removed itself.
        var work = new Task<Task>(async () =>
        {
            DateTime? next = null;

            try
            {
                // A check that runs longer than the lease loses it to another instance; it is cut short before that.
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                limit.CancelAfter(Lease - TimeSpan.FromSeconds(Math.Max(1, _options.TickSeconds)));

                next = await checker.CheckAsync(trigger, _instanceId, limit.Token);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                await store.SaveStateAsync(trigger.Id, _instanceId, new TriggerStateChange { Error = "The check took longer than the lease and was stopped." }, CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Event trigger {TriggerId} could not be checked", trigger.Id);
            }
            finally
            {
                try
                {
                    await store.ReleaseAsync(trigger.Id, _instanceId, next ?? timeProvider.GetUtcNow().UtcDateTime.AddSeconds(Math.Max(_options.TickSeconds, 10)), CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Event trigger {TriggerId} could not be released; its lease expires", trigger.Id);
                }

                _checks.TryRemove(trigger.Id, out _);
            }
        });

        _checks[trigger.Id] = work.Unwrap();
        work.Start(TaskScheduler.Default);
    }

    private void StartQueue(WorkflowTrigger trigger, CancellationToken stoppingToken)
    {
        var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);

        var work = new Task<Task>(async () =>
        {
            string error = null;

            try
            {
                error = await queueRunner.RunAsync(trigger, _instanceId, stop.Token);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Queue trigger {TriggerId} stopped", trigger.Id);
                error = ex.Message;
            }
            finally
            {
                try
                {
                    // Stopped by itself: tried again after a while, by any instance. Stopped from here: due right away.
                    var next = error != null ? timeProvider.GetUtcNow().UtcDateTime + _queueRetry : (DateTime?)null;

                    await store.ReleaseAsync(trigger.Id, _instanceId, next, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Queue trigger {TriggerId} could not be released; its lease expires", trigger.Id);
                }

                if (_queues.TryRemove(trigger.Id, out var held))
                    held.Stop.Dispose();
            }
        });

        _queues[trigger.Id] = new HeldQueue(trigger.Kind, trigger.Config, stop, work.Unwrap());
        work.Start(TaskScheduler.Default);
    }

    /// <summary>
    /// Renews the leases of the queues held, and stops those that were turned off, changed or taken over.
    /// </summary>
    private async Task KeepQueuesAsync(CancellationToken stoppingToken)
    {
        var held = _queues.ToArray();

        if (held.Length == 0)
            return;

        var current = (await store.RenewAsync([.. held.Select(h => h.Key)], _instanceId, Lease, stoppingToken)).ToDictionary(t => t.Id);

        foreach (var (id, queue) in held)
        {
            if (!current.TryGetValue(id, out var trigger) || trigger.Kind != queue.Kind || trigger.Config != queue.Config)
            {
                _logger.LogDebug("Queue trigger {TriggerId} is stopped here: it was changed, turned off or taken over", id);
                await CancelAsync(queue);
            }
        }
    }

    private static async Task CancelAsync(HeldQueue queue)
    {
        try
        {
            await queue.Stop.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
            // It stopped by itself.
        }
    }

    private async Task StopAllAsync()
    {
        foreach (var queue in _queues.Values)
            await CancelAsync(queue);

        var pending = _queues.Values.Select(q => q.Task).Concat(_checks.Values).ToArray();

        try
        {
            await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception)
        {
            // Leases that were not given back expire.
        }
    }
}
