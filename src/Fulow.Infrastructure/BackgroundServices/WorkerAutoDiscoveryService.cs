using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Fulow.Application.Dtos.AlertingDtos;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Messaging;
using Fulow.Application.Interfaces.Coordination;
using Fulow.Application.Utils.Constants;
using Fulow.Application.Utils.Scheduling;
using Fulow.Infrastructure.BackgroundServices.Base;
using Fulow.Infrastructure.Extensions;
using Fulow.Infrastructure.Persistence.Context;
using Fulow.Infrastructure.Telemetry;
using Milvasoft.Core.Abstractions;
using Milvasoft.Fulow.Sdk.Models;
using Milvasoft.Fulow.Sdk.Utils;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;


namespace Fulow.Infrastructure.BackgroundServices;

/// <summary>
/// Consumes worker registration and heartbeat messages from the message transport.
/// Stores runtime state in Redis for high performance.
/// </summary>
public class WorkerAutoDiscoveryService(IWorkerStore redisWorkerService,
                                        IMessageConsumerTransport transport,
                                        IOptions<WorkerAutoDiscoveryOptions> options,
                                        IAlertNotifier alertNotifier,
                                        ILoggerFactory loggerFactory,
                                        IServiceProvider serviceProvider,
                                        BackgroundServiceMetrics metrics,
                                        IMemoryStatsRegistry memoryStatsRegistry = null) : MemoryTrackedBackgroundService(loggerFactory, options.Value, memoryStatsRegistry)
{
    private readonly IWorkerStore _redisWorkerService = redisWorkerService;
    private readonly IMessageConsumerTransport _transport = transport;
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<WorkerAutoDiscoveryService>();
    private readonly WorkerAutoDiscoveryOptions _options = options.Value;
    private readonly IAlertNotifier _alertNotifier = alertNotifier;
    private readonly IServiceProvider _serviceProvider = serviceProvider;
    private readonly BackgroundServiceMetrics _metrics = metrics;
    private IMessageConsumer _registrationConsumer;
    private IMessageConsumer _heartbeatConsumer;

    // Heartbeat batch processing with per-instance deduplication
    private readonly SemaphoreSlim _batchLock = new(1, 1);

    // Per-instance deduplication: only keep latest heartbeat per instance
    // This dramatically reduces Redis load when workers send many heartbeats rapidly
    // The delivery travels with the heartbeat so the superseded message can be acknowledged.
    private readonly ConcurrentDictionary<string, (WorkerHeartbeatMessage Heartbeat, IMessageDelivery Delivery, DateTime ReceivedAt)> _latestHeartbeats = new();

    /// <inheritdoc/>
    protected override string ServiceName => "WorkerAutoDiscovery";

    /// <summary>
    /// Executes the background service to listen for worker messages.
    /// </summary>
    /// <param name="stoppingToken"></param>
    /// <returns></returns>
    protected override async Task ExecuteWithMemoryTrackingAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.Warning("Worker auto discovery is disabled. Skipping startup.");

            return;
        }

        _logger.Information("Worker auto discovery is starting...");

        // Start batch processor for heartbeats
        _ = Task.Run(async () =>
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(100, stoppingToken); // Process every 100ms

                try
                {
                    await ProcessHeartbeatBatchAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.Error(ex, "Error in heartbeat batch loop");
                }

                TrackMemoryAfterIteration();
            }
        }, stoppingToken);

        // Started once here: ConnectAndConsumeAsync runs again on every reconnect.
        _ = Task.Run(async () => await CleanupZombieWorkersAsync(stoppingToken), stoppingToken);

        await RabbitMQChannelExtensions.RunConsumerLoopAsync(ConnectAndConsumeAsync, _logger, ServiceName, failures =>
        {
            _alertNotifier.SendFireAndForget(AlertType.ServiceDegraded, new AlertPayload
            {
                Title = "WorkerAutoDiscovery Service Degraded",
                Message = $"WorkerAutoDiscoveryService failed to connect to {_transport.Name} after {failures} attempts. Workers cannot register; the service keeps retrying.",
                Severity = AlertSeverity.Critical,
                Source = nameof(WorkerAutoDiscoveryService),
                ThreadKey = "service-degraded-workerautodiscovery"
            });
        }, stoppingToken);
    }

    private async Task ConnectAndConsumeAsync(CancellationToken stoppingToken)
    {
        // Prefetch limits in-flight messages and prevents queue buildup during Redis slowdowns
        var registrationConsumer = await _transport.StartConsumerAsync(new ConsumerSubscription(WorkerConstant.Queues.WorkerRegistration, 10, ServiceName + ".Registration"),
                                                                       async delivery =>
                                                                       {
                                                                           await ProcessRegistrationAsync(delivery, stoppingToken);

                                                                           TrackMemoryAfterIteration();
                                                                       },
                                                                       stoppingToken);

        _registrationConsumer = registrationConsumer;

        IMessageConsumer heartbeatConsumer;

        try
        {
            // High prefetch for high-frequency heartbeats
            heartbeatConsumer = await _transport.StartConsumerAsync(new ConsumerSubscription(WorkerConstant.Queues.WorkerHeartbeat, 500, ServiceName + ".Heartbeat"),
                                                                    async delivery =>
                                                                    {
                                                                        await ProcessHeartbeatAsync(delivery, stoppingToken);

                                                                        TrackMemoryAfterIteration();
                                                                    },
                                                                    stoppingToken);
        }
        catch
        {
            await registrationConsumer.DisposeAsync();
            throw;
        }

        _heartbeatConsumer = heartbeatConsumer;

        // Keep running until cancellation or until either consumer dies
        await Task.WhenAny(registrationConsumer.Completion, heartbeatConsumer.Completion).WaitAsync(stoppingToken);

        await registrationConsumer.DisposeAsync();
        await heartbeatConsumer.DisposeAsync();
    }

    private async Task ProcessRegistrationAsync(IMessageDelivery delivery, CancellationToken cancellationToken)
    {
        try
        {
            // Skip processing if shutdown is requested
            if (cancellationToken.IsCancellationRequested)
            {
                _logger.Debug("Skipping registration processing due to shutdown");
                return;
            }

            var registration = JsonSerializer.Deserialize<WorkerDiscoveryRequest>(delivery.Body.Span, ConstantJsonOptions.PropNameCaseInsensitive);

            if (registration == null)
            {
                _logger.Debug("Failed to deserialize worker registration");

                await delivery.NackAsync(requeue: false, cancellationToken);

                return;
            }

            // Store in Redis (fast, in-memory)
            var success = await _redisWorkerService.RegisterWorkerAsync(registration, cancellationToken);

            if (success)
            {
                var existingWorker = await _redisWorkerService.GetWorkerAsync(registration.WorkerId, cancellationToken);
                var instanceCount = existingWorker?.Instances?.Count ?? 1;

                _metrics.RecordWorkerRegistration(registration.WorkerId);

                _logger.Information("Worker {WorkerId} (Instance: {InstanceId}) registered. Total instances: {Count}", registration.WorkerId, registration.InstanceId, instanceCount);

                // Fire-and-forget: sync RoutingPatterns in the DB for this worker's own jobs.
                _ = Task.Run(() => SyncRoutingPatternsAsync(registration, CancellationToken.None), CancellationToken.None);
            }
            else
            {
                _logger.Error("Failed to register worker {WorkerId}", registration.WorkerId);
            }

            await delivery.AckAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to process worker registration");

            await delivery.NackAsync(requeue: false, cancellationToken);
        }
    }

    /// <summary>
    /// Synchronizes the <see cref="Milvasoft.Fulow.Sdk.Domain.ScheduledJob.RoutingPattern"/> of a worker's jobs
    /// in the database whenever the worker (re)registers. Only jobs whose <c>WorkerId</c> equals the registering
    /// worker's id are touched. Jobs of the same type that belong to another worker are never reassigned (job type
    /// names are not globally unique); if that other worker is inactive a warning is logged for an operator instead.
    /// </summary>
    private async Task SyncRoutingPatternsAsync(WorkerDiscoveryRequest registration, CancellationToken cancellationToken)
    {
        try
        {
            if (registration.RoutingPatterns == null || registration.RoutingPatterns.Count == 0)
                return;

            await using var scope = _serviceProvider.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

            foreach (var (jobTypeName, newPattern) in registration.RoutingPatterns)
            {
                try
                {
                    // Case 1: jobs already owned by this worker — just refresh the routing pattern.
                    var updatedCount = await dbContext.ScheduledJobs
                        .Where(j => j.JobNameInWorker == jobTypeName && j.WorkerId == registration.WorkerId)
                        .ExecuteUpdateAsync(s => s.SetProperty(j => j.RoutingPattern, newPattern), cancellationToken);

                    if (updatedCount > 0)
                    {
                        _logger.Information("Updated RoutingPattern for {Count} '{JobType}' jobs (WorkerId={WorkerId}): {Pattern}", updatedCount, jobTypeName, registration.WorkerId, newPattern);
                        continue;
                    }

                    // Case 2: no jobs owned by this worker. Jobs of the same type that belong to a different
                    // WorkerId are NOT reassigned: the job type name is only unique within a worker, so two
                    // unrelated workers (different apps) can legitimately offer a class with the same name.
                    // Moving jobs across WorkerIds because the other worker is briefly offline (e.g. during a
                    // deploy) silently hijacks them. Stranded jobs are left for an operator; we only warn.
                    var otherWorkerIds = await dbContext.ScheduledJobs
                        .Where(j => j.JobNameInWorker == jobTypeName && j.WorkerId != registration.WorkerId)
                        .Select(j => j.WorkerId)
                        .Distinct()
                        .ToListAsync(cancellationToken);

                    foreach (var otherWorkerId in otherWorkerIds)
                    {
                        var otherWorker = await _redisWorkerService.GetWorkerAsync(otherWorkerId, cancellationToken);

                        if (otherWorker?.Instances?.Count > 0)
                            continue;

                        _logger.Warning("Worker '{NewWorker}' offers job type '{JobType}', which is also assigned to currently inactive worker '{OldWorker}'. Jobs are NOT reassigned automatically; if '{OldWorker}' was renamed or retired, recreate those jobs for '{NewWorker}'.", registration.WorkerId, jobTypeName, otherWorkerId, otherWorkerId, registration.WorkerId);
                    }
                }
                catch (Exception ex)
                {
                    _logger.Warning(ex, "Failed to sync routing pattern for job type '{JobType}'", jobTypeName);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "SyncRoutingPatternsAsync failed for worker '{WorkerId}'", registration.WorkerId);
        }
    }

    private async Task ProcessHeartbeatAsync(IMessageDelivery delivery, CancellationToken cancellationToken)
    {
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                _logger.Debug("Skipping heartbeat processing due to shutdown");
                return;
            }

            var heartbeat = JsonSerializer.Deserialize<WorkerHeartbeatMessage>(delivery.Body.Span, ConstantJsonOptions.PropNameCaseInsensitive);

            if (heartbeat == null)
            {
                await delivery.NackAsync(requeue: false, cancellationToken);
                return;
            }

            // Graceful shutdown - immediate processing
            if (heartbeat.IsStopping)
            {
                _logger.Warning("Worker instance {InstanceId} is shutting down gracefully, performing immediate cleanup", heartbeat.InstanceId);

                var success = await _redisWorkerService.RemoveWorkerInstanceAsync(heartbeat.WorkerId, heartbeat.InstanceId, cancellationToken);

                if (success)
                    _logger.Information("Worker instance {InstanceId} cleaned up successfully on graceful shutdown", heartbeat.InstanceId);

                await delivery.AckAsync(cancellationToken);
                return;
            }

            // Per-instance deduplication: only keep the latest heartbeat per instance
            // This prevents queue flooding when workers send many heartbeats rapidly
            var instanceKey = heartbeat.InstanceId;
            var now = DateTime.UtcNow;

            // Try to update existing entry or add new one
            _latestHeartbeats.AddOrUpdate(
                instanceKey,
                // Add new entry
                (heartbeat, delivery, now),
                // Update existing: keep newer heartbeat, ACK older delivery tag immediately
                (key, existing) =>
                {
                    // ACK the older message immediately (fire-and-forget, non-blocking)
                    if (heartbeat.Timestamp >= existing.Heartbeat.Timestamp)
                    {
                        // New heartbeat is newer - ACK the old one
                        _ = existing.Delivery.AckAsync(cancellationToken);
                        return (heartbeat, delivery, now);
                    }
                    else
                    {
                        // Existing heartbeat is newer - ACK the incoming one
                        _ = delivery.AckAsync(cancellationToken);
                        return existing;
                    }
                });

            _logger.Debug("Heartbeat stored for batch processing: {WorkerId}/{InstanceId} (Unique instances: {Count})", heartbeat.WorkerId, heartbeat.InstanceId, _latestHeartbeats.Count);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to process worker heartbeat");
            await delivery.NackAsync(requeue: false, cancellationToken);
        }
    }

    /// <summary>
    /// Process heartbeats in batch from the deduplication dictionary.
    /// Only the latest heartbeat per instance is processed, reducing Redis load significantly.
    /// </summary>
    private async Task ProcessHeartbeatBatchAsync(CancellationToken cancellationToken)
    {
        // Wait up to 50ms for lock (don't skip immediately, but don't block too long either)
        if (!await _batchLock.WaitAsync(50, cancellationToken))
            return;

        var sw = Stopwatch.StartNew();

        try
        {
            if (_latestHeartbeats.IsEmpty)
                return;

            // Snapshot and clear the dictionary atomically
            var snapshot = new List<(string InstanceId, WorkerHeartbeatMessage Heartbeat, IMessageDelivery Delivery)>();

            foreach (var kvp in _latestHeartbeats)
            {
                if (_latestHeartbeats.TryRemove(kvp.Key, out var entry))
                {
                    snapshot.Add((kvp.Key, entry.Heartbeat, entry.Delivery));
                }
            }

            if (snapshot.Count == 0)
                return;

            // Build batch for Redis (deduplicated - one per instance)
            var batch = snapshot.Select(s => (s.Heartbeat.WorkerId, s.Heartbeat.InstanceId, s.Heartbeat.CurrentJobs, s.Heartbeat.MemoryBytes, s.Heartbeat.CpuUsagePercent, s.Heartbeat.Timestamp)).ToList();

            var successCount = await _redisWorkerService.BulkUpdateHeartbeatsAsync(batch, cancellationToken);

            // ACK each message individually (can't use bulk ACK with deduplication since delivery tags aren't sequential)
            foreach (var (_, _, delivery) in snapshot)
                await delivery.AckAsync(cancellationToken);

            // Record metrics
            _metrics.RecordWorkerHeartbeats(successCount);
            _metrics.RecordHeartbeatProcessDuration(sw.Elapsed.TotalMilliseconds, batch.Count);
            _metrics.SetActiveWorkersCount(snapshot.Select(s => s.Heartbeat.WorkerId).Distinct().Count());

            _logger.Debug("Processed {SuccessCount}/{TotalCount} heartbeats in batch (deduplicated from {InstanceCount} instances)", successCount, batch.Count, snapshot.Count);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to process heartbeat batch");
        }
        finally
        {
            _batchLock.Release();
        }
    }

    /// <summary>
    /// Stops the background service and cleans up resources.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns></returns>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.Information("Worker auto discovery is stopping...");

        // Cancels the consumers and batch loop and waits for them, so nothing else touches the batch below.
        await base.StopAsync(cancellationToken);

        // Process remaining heartbeats before shutdown
        try
        {
            await ProcessHeartbeatBatchAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "Failed to process remaining heartbeats during shutdown");
        }

        // Stop the consumers only now: the heartbeats above still had to be acknowledged on them
        if (_registrationConsumer != null)
            await _registrationConsumer.DisposeAsync();

        if (_heartbeatConsumer != null)
            await _heartbeatConsumer.DisposeAsync();

        // Dispose semaphores last: the work above still needs them
        _batchLock?.Dispose();

        _logger.Information("Worker auto discovery stopped");
    }

    /// <summary>
    /// Dead instances waiting for a replacement before they are reported, by instance id.
    /// </summary>
    private readonly ConcurrentDictionary<string, PendingDisconnect> _pendingDisconnects = new();

    /// <summary>
    /// A dead worker instance that was cleaned up but not reported yet.
    /// </summary>
    private sealed record PendingDisconnect(string WorkerId, string InstanceId, DateTime LastHeartbeat, DateTime DetectedAt);

    /// <summary>
    /// Reports the dead instances whose worker did not come back within <see cref="RestartAlertRules.DisconnectGrace"/>,
    /// and drops, without an alert, those whose worker is running again under a new instance (a restart).
    /// </summary>
    private void FlushPendingDisconnects(List<CachedWorker> workers, DateTime now)
    {
        foreach (var (instanceId, pending) in _pendingDisconnects)
        {
            var worker = workers?.FirstOrDefault(w => w.WorkerId == pending.WorkerId);
            var heartbeatTimeoutSeconds = worker?.Metadata?.HeartbeatInterval > 0 ? worker.Metadata.HeartbeatInterval * 3 : 60;

            if (RestartAlertRules.HasLiveReplacement(worker, instanceId, now, heartbeatTimeoutSeconds))
            {
                _pendingDisconnects.TryRemove(instanceId, out _);
                _logger.Information("Worker {WorkerId} is back under a new instance; instance {InstanceId} is not reported as disconnected", pending.WorkerId, instanceId);
                continue;
            }

            if (now - pending.DetectedAt < RestartAlertRules.DisconnectGrace)
                continue;

            _pendingDisconnects.TryRemove(instanceId, out _);

            var secondsSinceLastHeartbeat = (now - pending.LastHeartbeat).TotalSeconds;

            _serviceProvider.GetService<Fulow.Application.Features.Ai.Agent.BackgroundAgentEvents>()?.Raise(ProjectDefaults.DefaultProjectId, Fulow.Domain.AgentEventType.WorkerOffline, $"worker:{pending.WorkerId}",
                                                                                                             $"Worker '{pending.WorkerId}' went offline",
                                                                                                             $"Worker {pending.WorkerId}, instance {instanceId}. Last heartbeat {secondsSinceLastHeartbeat:F0}s ago.");

            _alertNotifier.SendFireAndForget(AlertType.WorkerDisconnected, new AlertPayload
            {
                Title = "Worker Disconnected",
                Message = $"Worker instance '{instanceId}' (worker: {pending.WorkerId}) disconnected and has not come back. Last heartbeat was {secondsSinceLastHeartbeat:F0}s ago.",
                Severity = AlertSeverity.Warning,
                Source = nameof(WorkerAutoDiscoveryService),
                ThreadKey = $"worker-disconnected-{instanceId}",
                ActionLink = "/workers",

                // Workers do not declare a project yet; they all belong to the Default one.
                ProjectId = ProjectDefaults.DefaultProjectId,
                AdditionalData = new
                {
                    pending.WorkerId,
                    InstanceId = instanceId,
                    pending.LastHeartbeat,
                    SecondsSinceLastHeartbeat = secondsSinceLastHeartbeat
                }
            });
        }
    }

    /// <summary>
    /// Background task that detects dead worker instances (no heartbeat) and cleans up their consumer counts.
    /// Runs every 30 seconds to detect workers that haven't sent heartbeat for 60+ seconds. A dead instance is reported only
    /// if its worker has not come back under a new instance within <see cref="RestartAlertRules.DisconnectGrace"/>.
    /// </summary>
    private async Task CleanupZombieWorkersAsync(CancellationToken stoppingToken)
    {
        _logger.Information("Zombie worker cleanup task started (checks every 30s, timeout: 60s)");

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);

                    // Get all workers from Redis
                    var workers = await _redisWorkerService.GetAllWorkersAsync(stoppingToken);

                    foreach (var worker in workers)
                    {
                        if (worker.Instances == null || worker.Instances.Count == 0)
                            continue;

                        var now = DateTime.UtcNow;
                        // A worker that reports no interval must not count as dead on sight.
                        var heartbeatTimeoutSeconds = worker.Metadata?.HeartbeatInterval > 0 ? worker.Metadata.HeartbeatInterval * 3 : 60;
                        var deadInstances = worker.Instances.Where(i => i.LastHeartbeat != default && (now - i.LastHeartbeat).TotalSeconds > heartbeatTimeoutSeconds).ToList();

                        foreach (var deadInstance in deadInstances)
                        {
                            _logger.Warning("Detected dead worker instance: {InstanceId} (last heartbeat: {LastHeartbeat}, {Seconds}s ago)", deadInstance.InstanceId, deadInstance.LastHeartbeat, (now - deadInstance.LastHeartbeat).TotalSeconds);

                            // Cleanup consumer counts and instance metadata
                            var success = await _redisWorkerService.RemoveWorkerInstanceAsync(worker.WorkerId, deadInstance.InstanceId, stoppingToken);

                            if (success)
                            {
                                _logger.Information("Cleaned up dead worker instance: {InstanceId}", deadInstance.InstanceId);

                                // Not alerted yet: a restarting worker comes back with a new instance within moments.
                                _pendingDisconnects[deadInstance.InstanceId] = new PendingDisconnect(worker.WorkerId, deadInstance.InstanceId, deadInstance.LastHeartbeat, now);
                            }
                        }
                    }

                    // After the scan, so an instance found dead now is dropped at once if its replacement is already up.
                    FlushPendingDisconnects(workers, DateTime.UtcNow);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Error during zombie worker cleanup");
                }
            }
        }
        catch (OperationCanceledException)
        {
            _logger.Information("Zombie worker cleanup task stopped");
        }
    }
}
