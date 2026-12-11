using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Infrastructure.Services.Postgres;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Milvaion.Infrastructure.Services.RabbitMQ.Gateway;

/// <summary>
/// Settings of the worker gateway when the API runs on RabbitMQ.
/// </summary>
public sealed class RabbitMQGatewayOptions
{
    /// <summary>Configuration section.</summary>
    public const string SectionKey = "WorkerGateway:RabbitMQ";

    /// <summary>
    /// How long a job handed to a worker stays reserved for it without a renewal. After that its message goes back to the
    /// queue and is delivered again, as when a direct worker's connection drops.
    /// </summary>
    public int LeaseSeconds { get; set; } = 60;

    /// <summary>
    /// Whether HTTP workers may use the gateway on RabbitMQ. Off by default: the messages a worker holds stay on the API
    /// replica that delivered them, so with more than one replica HTTP requests of a worker must reach the same replica
    /// (sticky sessions). gRPC workers keep one stream, so they need nothing of the kind.
    /// </summary>
    public bool AllowHttp { get; set; }

    /// <summary>Messages delivered to a worker instance that no request takes within this time go back to their queue.</summary>
    public int UnclaimedReleaseSeconds { get; set; } = 5;

    /// <summary>How often a heartbeat checks that the scheduler still knows the instance, and registers it again if not.</summary>
    public int PresenceCheckSeconds { get; set; } = 30;
}

/// <summary>
/// The worker gateway on the RabbitMQ transport. Consumes the job queues of a worker on its behalf (the queues and bindings
/// a direct worker with the same id and job types declares), hands the messages out against the worker's credits and
/// acknowledges them when the worker settles; publishes registrations, heartbeats, status updates and logs to the queues
/// direct workers publish to. Cancellations come from the coordination signal bus (Redis Pub/Sub) as for direct workers.
/// </summary>
/// <remarks>
/// A worker instance gets one channel. Its consumers run only while a lease request waits, with a prefetch of the
/// request's credits, so the broker never pushes more than the worker asked for. Unacknowledged messages stay on the
/// channel: a lease that is not renewed in time, a channel that closes or an API that stops puts them back in their queue.
/// </remarks>
public sealed partial class RabbitMQWorkerGatewayService : IWorkerGatewayOperations, IAsyncDisposable
{
    private const int _maxJobs = 100;
    private const int _maxWaitSeconds = 30;
    private const int _maxRetryDelaySeconds = 7 * 24 * 3600;

    private readonly IGatewayBroker _broker;
    private readonly IWorkerGatewayDirectory _directory;
    private readonly RabbitMQGatewayOptions _options;
    private readonly IWorkerStore _workerStore;
    private readonly IProjectContext _projectContext;
    private readonly IMilvaLogger _logger;

    private readonly ConcurrentDictionary<string, Dictionary<string, string>> _queues = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte[]> _registrations = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTime> _presenceChecked = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Holder> _holders = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<long, Held> _held = new();
    private readonly ConcurrentDictionary<Guid, Held> _heldByOccurrence = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly Task _sweeper;
    private long _nextId;

    /// <summary>
    /// Creates the gateway.
    /// </summary>
    public RabbitMQWorkerGatewayService(IGatewayBroker broker,
                                        IWorkerGatewayDirectory directory,
                                        IOptions<RabbitMQGatewayOptions> options,
                                        ILoggerFactory loggerFactory,
                                        IWorkerStore workerStore = null,
                                        IProjectContext projectContext = null)
        : this(broker, directory, options, loggerFactory, workerStore, projectContext, startSweeper: true)
    {
    }

    internal RabbitMQWorkerGatewayService(IGatewayBroker broker,
                                          IWorkerGatewayDirectory directory,
                                          IOptions<RabbitMQGatewayOptions> options,
                                          ILoggerFactory loggerFactory,
                                          IWorkerStore workerStore,
                                          IProjectContext projectContext,
                                          bool startSweeper)
    {
        _broker = broker;
        _directory = directory;
        _options = options?.Value ?? new RabbitMQGatewayOptions();
        _workerStore = workerStore;
        _projectContext = projectContext;
        _logger = loggerFactory.CreateMilvaLogger<RabbitMQWorkerGatewayService>();
        _sweeper = startSweeper ? Task.Run(SweepLoopAsync) : Task.CompletedTask;
    }

    /// <summary>The clock. Replaced by tests.</summary>
    internal Func<DateTime> UtcNow { get; set; } = () => DateTime.UtcNow;

    /// <inheritdoc/>
    public int LeaseSeconds => Math.Max(5, _options.LeaseSeconds);

    /// <summary>Whether HTTP workers may use this gateway (<see cref="RabbitMQGatewayOptions.AllowHttp"/>).</summary>
    public bool AllowsHttp => _options.AllowHttp;

    #region Registration

    /// <summary>
    /// Binds the worker to the key, declares its job queues and passes the registration on to the scheduler.
    /// </summary>
    public async Task<GatewayRegistration> RegisterAsync(GatewayCaller caller, WorkerDiscoveryRequest registration, CancellationToken cancellationToken)
    {
        if (!WorkerGatewayDirectory.IsValid(registration))
            return GatewayRegistration.InvalidWorkerId;

        var bound = await _directory.BindAsync(caller, registration, cancellationToken);

        if (bound != GatewayRegistration.Registered)
        {
            if (bound == GatewayRegistration.TakenByAnotherProject)
                _logger.Warning("Api key {ApiKeyId} tried to register worker {WorkerId}, which belongs to another project", caller.ApiKeyId, registration.WorkerId);

            return bound;
        }

        // The scheduler routes the worker's jobs by these patterns, so the worker must not name another worker's.
        registration.RoutingPatterns = ResolveRoutingPatterns(registration.WorkerId, registration.RoutingPatterns, registration.JobTypes);

        var queues = registration.RoutingPatterns.ToDictionary(p => QueueName(p.Value), p => p.Key, StringComparer.Ordinal);

        await _broker.DeclareJobQueuesAsync([.. registration.RoutingPatterns.Values.Distinct().Select(p => (QueueName(p), p))], cancellationToken);

        _queues[WorkerKey(caller, registration.WorkerId)] = queues;

        var body = JsonSerializer.SerializeToUtf8Bytes(registration);

        _registrations[InstanceKey(caller, registration.WorkerId, registration.InstanceId)] = body;

        await _broker.PublishAsync(string.Empty, WorkerConstant.Queues.WorkerRegistration, body, null, null, cancellationToken);

        return GatewayRegistration.Registered;
    }

    /// <inheritdoc/>
    public Task<bool> IsRegisteredAsync(GatewayCaller caller, string workerId, CancellationToken cancellationToken)
        => _directory.IsRegisteredAsync(caller, workerId, cancellationToken);

    /// <summary>
    /// Passes a heartbeat on, and registers the instance again when the scheduler has forgotten it, as a direct worker does.
    /// </summary>
    public async Task HeartbeatAsync(WorkerHeartbeatMessage heartbeat, CancellationToken cancellationToken)
    {
        await _broker.PublishAsync(string.Empty, WorkerConstant.Queues.WorkerHeartbeat, JsonSerializer.SerializeToUtf8Bytes(heartbeat), null, null, cancellationToken);

        await RegisterAgainIfForgottenAsync(heartbeat, cancellationToken);
    }

    private async Task RegisterAgainIfForgottenAsync(WorkerHeartbeatMessage heartbeat, CancellationToken cancellationToken)
    {
        if (_workerStore == null || string.IsNullOrEmpty(heartbeat?.WorkerId) || string.IsNullOrEmpty(heartbeat.InstanceId))
            return;

        var registration = _registrations.FirstOrDefault(r => r.Key.EndsWith($"|{heartbeat.WorkerId.ToLowerInvariant()}|{heartbeat.InstanceId}", StringComparison.Ordinal));

        if (registration.Value == null)
            return;

        var now = UtcNow();

        if (_presenceChecked.TryGetValue(registration.Key, out var checkedAt) && now - checkedAt < TimeSpan.FromSeconds(Math.Max(5, _options.PresenceCheckSeconds)))
            return;

        _presenceChecked[registration.Key] = now;

        CachedWorker worker;

        using (_projectContext?.EnterSystemScope())
            worker = await _workerStore.GetWorkerAsync(heartbeat.WorkerId, cancellationToken);

        if (worker != null && worker.Instances.Any(i => string.Equals(i.InstanceId, heartbeat.InstanceId, StringComparison.Ordinal)))
            return;

        _logger.Warning("The scheduler does not know gateway worker instance {InstanceId} any more. Registering it again.", heartbeat.InstanceId);

        await _broker.PublishAsync(string.Empty, WorkerConstant.Queues.WorkerRegistration, registration.Value, null, null, cancellationToken);
    }

    #endregion

    #region Reports

    /// <summary>
    /// Passes the status updates on whose occurrences are the worker's. Updates about a job this replica holds for another
    /// instance of the worker are left out (fencing).
    /// </summary>
    public async Task<int> StatusesAsync(GatewayCaller caller, string workerId, List<JobStatusUpdateMessage> messages, CancellationToken cancellationToken)
    {
        var allowed = await _directory.GetAllowedOccurrencesAsync(caller, workerId, [.. messages.Select(m => m.OccurrenceId).Distinct()], cancellationToken);
        var accepted = 0;

        foreach (var message in messages)
        {
            if (!allowed.TryGetValue(message.OccurrenceId, out var occurrence) || IsFenced(message))
                continue;

            // Counters and the running flag go by job id, so it has to be the occurrence's own.
            message.JobId = occurrence.JobId;

            await _broker.PublishAsync(string.Empty, WorkerConstant.Queues.StatusUpdates, JsonSerializer.SerializeToUtf8Bytes(message), null, null, cancellationToken);

            accepted++;
        }

        return accepted;
    }

    private bool IsFenced(JobStatusUpdateMessage message)
    {
        if (string.IsNullOrEmpty(message.InstanceId) || !_heldByOccurrence.TryGetValue(message.OccurrenceId, out var held))
            return false;

        if (string.Equals(held.Holder.InstanceId, message.InstanceId, StringComparison.Ordinal) || held.Holder.InstanceId.Length == 0)
            return false;

        _logger.Warning("Refused status updates of worker instance {InstanceId} for occurrence {OccurrenceId}: instance {Holder} holds the job", message.InstanceId, message.OccurrenceId, held.Holder.InstanceId);

        return true;
    }

    /// <summary>
    /// Passes the log entries on whose occurrences are the worker's.
    /// </summary>
    public async Task<int> LogsAsync(GatewayCaller caller, string workerId, List<WorkerLogMessage> logs, CancellationToken cancellationToken)
    {
        var allowed = await _directory.GetAllowedOccurrencesAsync(caller, workerId, [.. logs.Where(l => l?.Log != null).Select(l => l.OccurrenceId).Distinct()], cancellationToken);
        var accepted = logs.Where(l => l?.Log != null && allowed.ContainsKey(l.OccurrenceId)).ToList();

        if (accepted.Count > 0)
            await _broker.PublishAsync(string.Empty, WorkerConstant.Queues.WorkerLogs, JsonSerializer.SerializeToUtf8Bytes(new WorkerLogBatchMessage { Logs = accepted }), null, null, cancellationToken);

        return accepted.Count;
    }

    /// <inheritdoc/>
    /// <summary>
    /// Publishes external scheduler events of a gRPC or HTTP worker to the queues a broker client would publish to. Over a
    /// broker no project is declared, so new jobs land in the Default project, as they do for schedulers on the broker.
    /// </summary>
    public async Task<int> ExternalRegistrationsAsync(GatewayCaller caller, List<ExternalJobRegistrationMessage> messages, CancellationToken cancellationToken)
    {
        foreach (var message in messages)
            await _broker.PublishAsync(string.Empty, WorkerConstant.Queues.ExternalJobRegistration, JsonSerializer.SerializeToUtf8Bytes(message), null, null, cancellationToken);

        return messages.Count;
    }

    /// <inheritdoc/>
    public async Task<int> ExternalOccurrencesAsync(GatewayCaller caller, List<ExternalJobOccurrenceMessage> messages, CancellationToken cancellationToken)
    {
        foreach (var message in messages)
            await _broker.PublishAsync(string.Empty, WorkerConstant.Queues.ExternalJobOccurrence, JsonSerializer.SerializeToUtf8Bytes(message), null, null, cancellationToken);

        return messages.Count;
    }

    /// <inheritdoc/>
    public Task<GatewayCancellationResponse> CancellationsAsync(GatewayCaller caller, GatewayCancellationRequest request, CancellationToken cancellationToken)
        => _directory.CancellationsAsync(caller, request, cancellationToken);

    #endregion

    #region Leases

    /// <summary>
    /// Hands out up to <see cref="GatewayLeaseRequest.MaxJobs"/> jobs of the worker's queues, waiting for one if there is none.
    /// </summary>
    public async Task<GatewayLeaseResponse> LeaseAsync(GatewayCaller caller, GatewayLeaseRequest request, CancellationToken cancellationToken)
    {
        var response = new GatewayLeaseResponse { LeaseSeconds = LeaseSeconds };
        var queues = await GetQueuesAsync(caller, request.WorkerId, cancellationToken);
        var excluded = new HashSet<string>(request.ExcludedJobTypes ?? [], StringComparer.OrdinalIgnoreCase);
        var active = queues.Where(q => !excluded.Contains(q.Value)).Select(q => q.Key).ToList();
        var maxJobs = Math.Clamp(request.MaxJobs, 1, _maxJobs);
        // Real time, not the lease clock: this is how long the request waits.
        var deadline = DateTime.UtcNow.AddSeconds(Math.Clamp(request.WaitSeconds, 0, _maxWaitSeconds));

        if (active.Count == 0)
        {
            await WaitQuietlyAsync(deadline, cancellationToken);
            return response;
        }

        var holder = await GetHolderAsync(caller, request.WorkerId, request.InstanceId ?? string.Empty, cancellationToken);

        await holder.LeaseLock.WaitAsync(cancellationToken);

        try
        {
            holder.Queues = queues;
            holder.Leasing = true;

            while (true)
            {
                var taken = holder.Take(maxJobs - response.Jobs.Count, excluded);

                if (taken.Count > 0)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        // Nobody is left to receive them; the next request takes them.
                        holder.PutBack(taken);
                        return new GatewayLeaseResponse { LeaseSeconds = LeaseSeconds };
                    }

                    response.Jobs.AddRange(await HandOutAsync(caller, holder, taken));

                    if (response.Jobs.Count > 0)
                        return response;
                }

                if (!holder.Consuming)
                {
                    // Only as many messages as the worker has credits for.
                    await holder.Channel.ConsumeAsync(active, (ushort)maxJobs, CancellationToken.None);
                    holder.Consuming = true;
                }

                var left = deadline - DateTime.UtcNow;

                if (left <= TimeSpan.Zero || cancellationToken.IsCancellationRequested)
                    return response;

                try
                {
                    await holder.WaitForDeliveryAsync(left, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    return response;
                }
            }
        }
        finally
        {
            if (holder.Consuming)
            {
                try
                {
                    await holder.Channel.StopConsumingAsync(CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.Debug("Could not stop consuming for worker {WorkerId}: {Message}", holder.WorkerId, ex.Message);
                }

                holder.Consuming = false;
            }

            holder.Leasing = false;
            holder.LastUsed = UtcNow();
            holder.LeaseLock.Release();
        }
    }

    /// <summary>
    /// Renews leases of the worker, and names those that are not held any more, so their runs can be stopped.
    /// </summary>
    public Task<GatewayRenewResponse> RenewAsync(GatewayCaller caller, GatewayRenewRequest request, CancellationToken cancellationToken)
    {
        var response = new GatewayRenewResponse();
        var expiresAt = UtcNow().AddSeconds(LeaseSeconds);

        foreach (var lease in request.Leases ?? [])
        {
            if (TryGetHeld(caller, request.WorkerId, lease.Id, lease.LeaseId, out var held) && held.Holder.Channel.IsOpen)
            {
                held.ExpiresAt = expiresAt;
                held.Holder.LastUsed = UtcNow();
                response.Renewed++;
            }
            else if (!response.Lost.Contains(lease.Id))
            {
                response.Lost.Add(lease.Id);
            }
        }

        return Task.FromResult(response);
    }

    /// <summary>
    /// Settles a job the worker holds: acknowledges it, puts it back, retries it after a delay or dead-letters it.
    /// </summary>
    /// <returns>False if the job is not held, for example because its lease expired.</returns>
    public async Task<bool> SettleAsync(GatewayCaller caller, GatewaySettleRequest request, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(request.Settlement) || !TryGetHeld(caller, request.WorkerId, request.Id, request.LeaseId, out var held) || !held.Holder.Channel.IsOpen)
            return false;

        // Whoever removes it settles it.
        if (!Release(held))
            return false;

        var channel = held.Holder.Channel;
        var tag = held.Delivery.DeliveryTag;

        try
        {
            switch (request.Settlement)
            {
                case GatewaySettlement.Ack:
                    await channel.AckAsync(tag, CancellationToken.None);
                    break;

                case GatewaySettlement.Requeue:
                    await channel.NackAsync(tag, requeue: true, CancellationToken.None);
                    break;

                case GatewaySettlement.Retry:
                    held.Holder.PendingRetries.TryAdd(held.Id, 0);
                    _ = RetryAsync(held, request);
                    break;

                case GatewaySettlement.DeadLetter:
                    await DeadLetterAsync(held, request.Exception, request.Status, request.RetryCount, request.MaxRetries);
                    break;
            }

            return true;
        }
        catch (Exception ex)
        {
            // The channel is gone, and with it the message: the broker delivers it again.
            _logger.Warning(ex, "Could not settle job message {Id} of worker {WorkerId}. It is delivered again.", request.Id, request.WorkerId);

            return false;
        }
    }

    /// <summary>
    /// The worker's connection is gone: messages delivered for the instance and not handed out go back to their queues.
    /// The jobs it holds go back when their leases expire, unless the instance renews them over a new connection.
    /// </summary>
    public async Task ReleaseAsync(GatewayCaller caller, string workerId, string instanceId)
    {
        if (string.IsNullOrEmpty(workerId) || !_holders.TryGetValue(InstanceKey(caller, workerId, instanceId ?? string.Empty), out var holder))
            return;

        await RequeueUnclaimedAsync(holder, TimeSpan.Zero);
    }

    private async Task<List<GatewayJob>> HandOutAsync(GatewayCaller caller, Holder holder, List<GatewayDelivery> deliveries)
    {
        Dictionary<Guid, GatewayOccurrence> allowed;

        try
        {
            allowed = await _directory.GetAllowedOccurrencesAsync(caller, holder.WorkerId, [.. deliveries.Select(ReadOccurrenceId).Where(id => id != Guid.Empty).Distinct()], CancellationToken.None);
        }
        catch
        {
            holder.PutBack(deliveries);
            throw;
        }

        var jobs = new List<GatewayJob>();
        var expiresAt = UtcNow().AddSeconds(LeaseSeconds);

        foreach (var delivery in deliveries)
        {
            var occurrenceId = ReadOccurrenceId(delivery);

            if (!allowed.ContainsKey(occurrenceId))
            {
                // A job of another project that names this worker id, or of no known occurrence. It cannot reach a worker
                // of its project through this worker id, so it fails instead of waiting forever.
                await RefuseAsync(holder, delivery, occurrenceId, "The job names a gateway worker of another project.");
                continue;
            }

            var held = new Held(Interlocked.Increment(ref _nextId), Guid.NewGuid(), holder, delivery, occurrenceId) { ExpiresAt = expiresAt };

            _held[held.Id] = held;
            _heldByOccurrence[occurrenceId] = held;

            jobs.Add(new GatewayJob
            {
                Id = held.Id,
                LeaseId = held.LeaseId,
                OccurrenceId = occurrenceId,
                RetryCount = ReadInt(delivery.Headers, "x-retry-count"),
                Redelivered = delivery.Redelivered,
                Body = Encoding.UTF8.GetString(delivery.Body)
            });
        }

        return jobs;
    }

    private async Task RefuseAsync(Holder holder, GatewayDelivery delivery, Guid occurrenceId, string reason)
    {
        _logger.Warning("Job message for occurrence {OccurrenceId} was not handed to gateway worker {WorkerId}: {Reason}", occurrenceId, holder.WorkerId, reason);

        try
        {
            var job = ReadJob(delivery.Body);

            if (occurrenceId != Guid.Empty && job?.Id is { } jobId && jobId != Guid.Empty)
            {
                await _broker.PublishAsync(string.Empty, WorkerConstant.Queues.StatusUpdates, JsonSerializer.SerializeToUtf8Bytes(new JobStatusUpdateMessage
                {
                    OccurrenceId = occurrenceId,
                    JobId = jobId,
                    Status = JobOccurrenceStatus.Failed,
                    EndTime = DateTime.UtcNow,
                    Exception = reason,
                    MessageTimestamp = DateTime.UtcNow
                }), null, null, CancellationToken.None);
            }

            await PublishDeadLetterAsync(delivery, reason, JobOccurrenceStatus.Failed, ReadInt(delivery.Headers, "x-retry-count"), 0);
            await holder.Channel.AckAsync(delivery.DeliveryTag, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "Could not fail the refused job message for occurrence {OccurrenceId}", occurrenceId);
        }
    }

    /// <summary>
    /// Waits out the retry delay with the message still unacknowledged, then publishes the next attempt to the job's queue
    /// and acknowledges the original, as a direct worker does. If the API stops meanwhile, the original is delivered again.
    /// </summary>
    private async Task RetryAsync(Held held, GatewaySettleRequest request)
    {
        try
        {
            var delay = TimeSpan.FromSeconds(Math.Clamp(request.DelaySeconds, 0, _maxRetryDelaySeconds));

            if (delay > TimeSpan.Zero)
                await Task.Delay(delay, _stopping.Token);

            if (!held.Holder.Channel.IsOpen)
                return;

            var headers = held.Delivery.Headers.ToDictionary(h => h.Key, h => h.Value, StringComparer.Ordinal);

            headers["CorrelationId"] = held.OccurrenceId.ToString();
            headers["x-retry-count"] = Math.Max(0, request.RetryCount);
            headers["MaxRetries"] = Math.Max(0, request.MaxRetries);

            await _broker.PublishAsync(string.Empty, held.Delivery.Queue, held.Delivery.Body, headers, held.OccurrenceId.ToString(), CancellationToken.None);
            await held.Holder.Channel.AckAsync(held.Delivery.DeliveryTag, CancellationToken.None);
        }
        catch (OperationCanceledException)
        {
            // The API stops: the unacknowledged original is delivered again.
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "Could not retry job message {Id} of worker {WorkerId}. The original is delivered again.", held.Id, held.Holder.WorkerId);
        }
        finally
        {
            held.Holder.PendingRetries.TryRemove(held.Id, out _);
        }
    }

    private async Task DeadLetterAsync(Held held, string exception, JobOccurrenceStatus status, int retryCount, int maxRetries)
    {
        await PublishDeadLetterAsync(held.Delivery, exception, status == 0 ? JobOccurrenceStatus.Failed : status, retryCount, maxRetries);
        await held.Holder.Channel.AckAsync(held.Delivery.DeliveryTag, CancellationToken.None);
    }

    private Task PublishDeadLetterAsync(GatewayDelivery delivery, string exception, JobOccurrenceStatus status, int retryCount, int maxRetries)
    {
        var job = ReadJob(delivery.Body) ?? new DlqJobMessage();
        var occurrenceId = ReadOccurrenceId(delivery).ToString();

        job.Status = status;
        job.Exception = exception;

        var headers = new Dictionary<string, object>
        {
            ["CorrelationId"] = occurrenceId,
            ["x-retry-count"] = Math.Max(0, retryCount),
            ["MaxRetries"] = Math.Max(0, maxRetries)
        };

        return _broker.PublishAsync(WorkerConstant.DeadLetterExchangeName, WorkerConstant.DeadLetterRoutingKey, JsonSerializer.SerializeToUtf8Bytes(job), headers, occurrenceId, CancellationToken.None);
    }

    #endregion

    #region Holders and sweeping

    private async Task<Holder> GetHolderAsync(GatewayCaller caller, string workerId, string instanceId, CancellationToken cancellationToken)
    {
        var key = InstanceKey(caller, workerId, instanceId);

        while (true)
        {
            var holder = _holders.GetOrAdd(key, _ => new Holder(caller, workerId, instanceId, UtcNow));

            await holder.OpenLock.WaitAsync(cancellationToken);

            try
            {
                if (holder.Disposed)
                    continue;

                if (holder.Channel is { IsOpen: true })
                    return holder;

                if (holder.Channel != null)
                    await DropAsync(holder, closeChannel: true);

                holder.Channel = await _broker.OpenChannelAsync(holder.Deliver, cancellationToken);
                holder.LastUsed = UtcNow();

                return holder;
            }
            finally
            {
                holder.OpenLock.Release();
            }
        }
    }

    private async Task SweepLoopAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));

        try
        {
            while (await timer.WaitForNextTickAsync(_stopping.Token))
            {
                try
                {
                    await SweepAsync();
                }
                catch (Exception ex)
                {
                    _logger.Warning(ex, "The RabbitMQ worker gateway sweep failed");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed.
        }
    }

    /// <summary>
    /// Puts expired leases and unclaimed messages back in their queues and closes channels nobody uses.
    /// </summary>
    internal async Task SweepAsync()
    {
        var now = UtcNow();

        foreach (var held in _held.Values)
        {
            if (held.ExpiresAt > now || !Release(held))
                continue;

            _logger.Warning("The lease of job message {Id} held by worker instance {InstanceId} expired. It goes back to its queue.", held.Id, held.Holder.InstanceId);

            try
            {
                if (held.Holder.Channel.IsOpen)
                    await held.Holder.Channel.NackAsync(held.Delivery.DeliveryTag, requeue: true, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.Debug("Could not requeue expired job message {Id}: {Message}", held.Id, ex.Message);
            }
        }

        foreach (var (key, holder) in _holders)
        {
            if (holder.Channel is { IsOpen: false } && !holder.Leasing)
            {
                // The broker has put its messages back already; the next request opens a new channel.
                await DropAsync(holder, closeChannel: true);
                continue;
            }

            if (!holder.Leasing)
                await RequeueUnclaimedAsync(holder, TimeSpan.FromSeconds(Math.Max(0, _options.UnclaimedReleaseSeconds)));

            var idle = !holder.Leasing
                       && holder.BufferCount == 0
                       && holder.PendingRetries.IsEmpty
                       && !_held.Values.Any(h => ReferenceEquals(h.Holder, holder))
                       && now - holder.LastUsed > TimeSpan.FromSeconds(LeaseSeconds * 2);

            if (!idle || !await holder.LeaseLock.WaitAsync(0))
                continue;

            try
            {
                if (_holders.TryRemove(new KeyValuePair<string, Holder>(key, holder)))
                {
                    holder.Disposed = true;
                    await DropAsync(holder, closeChannel: true);
                }
            }
            finally
            {
                holder.LeaseLock.Release();
            }
        }
    }

    private async Task RequeueUnclaimedAsync(Holder holder, TimeSpan olderThan)
    {
        foreach (var delivery in holder.TakeOlderThan(UtcNow() - olderThan))
        {
            try
            {
                if (holder.Channel is { IsOpen: true })
                    await holder.Channel.NackAsync(delivery.DeliveryTag, requeue: true, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.Debug("Could not requeue unclaimed job message of worker {WorkerId}: {Message}", holder.WorkerId, ex.Message);
            }
        }
    }

    private async Task DropAsync(Holder holder, bool closeChannel)
    {
        foreach (var held in _held.Values.Where(h => ReferenceEquals(h.Holder, holder)).ToList())
            Release(held);

        holder.TakeOlderThan(DateTime.MaxValue);

        if (closeChannel && holder.Channel != null)
        {
            var channel = holder.Channel;

            holder.Channel = null;

            try
            {
                await channel.DisposeAsync();
            }
            catch (Exception ex)
            {
                _logger.Debug("Closing the channel of worker {WorkerId} failed: {Message}", holder.WorkerId, ex.Message);
            }
        }
    }

    private bool Release(Held held)
    {
        if (!_held.TryRemove(new KeyValuePair<long, Held>(held.Id, held)))
            return false;

        _heldByOccurrence.TryRemove(new KeyValuePair<Guid, Held>(held.OccurrenceId, held));

        return true;
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        await _stopping.CancelAsync();
        await _sweeper;

        foreach (var holder in _holders.Values)
            await DropAsync(holder, closeChannel: true);

        _holders.Clear();
        _stopping.Dispose();
    }

    #endregion

    #region Helpers

    private bool TryGetHeld(GatewayCaller caller, string workerId, long id, Guid leaseId, out Held held)
        => _held.TryGetValue(id, out held)
           && held.LeaseId == leaseId
           && held.Holder.Caller.ProjectId == caller.ProjectId
           && string.Equals(held.Holder.WorkerId, workerId, StringComparison.OrdinalIgnoreCase);

    private async Task<Dictionary<string, string>> GetQueuesAsync(GatewayCaller caller, string workerId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(workerId))
            return [];

        var key = WorkerKey(caller, workerId);

        if (_queues.TryGetValue(key, out var queues))
            return queues;

        if (_workerStore == null)
            return [];

        // Registered through another API replica: the scheduler's worker registry has its routing patterns.
        CachedWorker worker;

        using (_projectContext?.EnterSystemScope())
            worker = await _workerStore.GetWorkerAsync(workerId, cancellationToken);

        if (worker == null)
            return [];

        var patterns = ResolveRoutingPatterns(workerId, worker.RoutingPatterns, worker.RoutingPatterns?.Keys.ToList());

        return _queues[key] = patterns.ToDictionary(p => QueueName(p.Value), p => p.Key, StringComparer.Ordinal);
    }

    /// <summary>
    /// The routing patterns the gateway consumes for a worker: those it registered that start with its own worker id and
    /// match single words only; any other is replaced with the pattern a direct worker generates for the job type.
    /// </summary>
    internal static Dictionary<string, string> ResolveRoutingPatterns(string workerId, IDictionary<string, string> registered, IEnumerable<string> jobTypes)
    {
        var prefix = $"{workerId.ToLowerInvariant()}.";
        var patterns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var jobType in (registered?.Keys ?? Enumerable.Empty<string>()).Concat(jobTypes ?? []).Where(t => !string.IsNullOrWhiteSpace(t)))
        {
            if (patterns.ContainsKey(jobType))
                continue;

            var pattern = registered != null && registered.TryGetValue(jobType, out var value) ? value : null;

            patterns[jobType] = IsOwnPattern(pattern, prefix) ? pattern : DefaultPattern(jobType, workerId);
        }

        return patterns;
    }

    private static bool IsOwnPattern(string pattern, string prefix)
        => !string.IsNullOrEmpty(pattern)
           && pattern.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
           && RoutingPatternChars().IsMatch(pattern)
           && pattern.Split('.').All(word => word.Length > 0 && (word == "*" || !word.Contains('*')));

    /// <summary>The pattern a direct worker generates for a job type (WorkerServiceCollectionExtensions.GenerateRoutingPattern).</summary>
    internal static string DefaultPattern(string jobType, string workerId)
    {
        var name = jobType.EndsWith("Job", StringComparison.OrdinalIgnoreCase) ? jobType[..^3] : jobType;

        return $"{workerId.ToLowerInvariant()}.{name.ToLowerInvariant()}.*";
    }

    /// <summary>The queue a direct worker consumes for a routing pattern.</summary>
    internal static string QueueName(string pattern) => $"{WorkerConstant.Queues.Jobs}.{pattern.Replace("*", "wildcard").Replace("#", "all")}";

    [GeneratedRegex("^[A-Za-z0-9._*-]{1,255}$", RegexOptions.CultureInvariant)]
    private static partial Regex RoutingPatternChars();

    private static string WorkerKey(GatewayCaller caller, string workerId) => $"{caller.ProjectId}|{workerId.ToLowerInvariant()}";

    private static string InstanceKey(GatewayCaller caller, string workerId, string instanceId) => $"{WorkerKey(caller, workerId)}|{instanceId}";

    /// <summary>The occurrence of a job message, read as a direct worker reads it.</summary>
    internal static Guid ReadOccurrenceId(GatewayDelivery delivery)
    {
        foreach (var name in new[] { "OccurrenceId", "CorrelationId" })
        {
            if (delivery.Headers.TryGetValue(name, out var value) && Guid.TryParse(value?.ToString(), out var id))
                return id;
        }

        return Guid.TryParse(delivery.CorrelationId, out var fallback) ? fallback : Guid.Empty;
    }

    private static int ReadInt(IReadOnlyDictionary<string, object> headers, string name)
        => headers.TryGetValue(name, out var value) && value switch
        {
            int i => (int?)i,
            long l => (int)l,
            byte b => b,
            short s => s,
            string text when int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
            _ => null
        } is { } result ? result : 0;

    private static DlqJobMessage ReadJob(byte[] body)
    {
        try
        {
            return JsonSerializer.Deserialize<DlqJobMessage>(body, _readOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static readonly JsonSerializerOptions _readOptions = new() { PropertyNameCaseInsensitive = true };

    private static async Task WaitQuietlyAsync(DateTime deadline, CancellationToken cancellationToken)
    {
        var left = deadline - DateTime.UtcNow;

        if (left <= TimeSpan.Zero)
            return;

        try
        {
            await Task.Delay(left, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // The caller gave up.
        }
    }

    #endregion

    private sealed class Held(long id, Guid leaseId, Holder holder, GatewayDelivery delivery, Guid occurrenceId)
    {
        public long Id { get; } = id;

        public Guid LeaseId { get; } = leaseId;

        public Holder Holder { get; } = holder;

        public GatewayDelivery Delivery { get; } = delivery;

        public Guid OccurrenceId { get; } = occurrenceId;

        public DateTime ExpiresAt { get; set; }
    }

    /// <summary>
    /// One worker instance: its channel, and the messages delivered to it that no request has taken yet.
    /// </summary>
    private sealed class Holder(GatewayCaller caller, string workerId, string instanceId, Func<DateTime> clock)
    {
        private readonly Lock _sync = new();
        private readonly List<(GatewayDelivery Delivery, DateTime ReceivedAt)> _buffer = [];
        private TaskCompletionSource _arrived = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public GatewayCaller Caller { get; } = caller;

        public string WorkerId { get; } = workerId;

        public string InstanceId { get; } = instanceId;

        public IGatewayBrokerChannel Channel { get; set; }

        public SemaphoreSlim LeaseLock { get; } = new(1, 1);

        public SemaphoreSlim OpenLock { get; } = new(1, 1);

        public ConcurrentDictionary<long, byte> PendingRetries { get; } = new();

        /// <summary>Queue → job type, of the request that consumes.</summary>
        public Dictionary<string, string> Queues { get; set; } = [];

        public bool Consuming { get; set; }

        public bool Leasing { get; set; }

        public bool Disposed { get; set; }

        public DateTime LastUsed { get; set; } = clock();

        public int BufferCount
        {
            get
            {
                lock (_sync)
                    return _buffer.Count;
            }
        }

        public Task Deliver(GatewayDelivery delivery)
        {
            lock (_sync)
            {
                _buffer.Add((delivery, clock()));
                _arrived.TrySetResult();
            }

            return Task.CompletedTask;
        }

        public List<GatewayDelivery> Take(int max, HashSet<string> excluded)
        {
            var taken = new List<GatewayDelivery>();

            lock (_sync)
            {
                for (var i = 0; i < _buffer.Count && taken.Count < max; i++)
                {
                    var delivery = _buffer[i].Delivery;

                    if (Queues.TryGetValue(delivery.Queue, out var jobType) && excluded.Contains(jobType))
                        continue;

                    taken.Add(delivery);
                    _buffer.RemoveAt(i--);
                }

                // What is left is of excluded job types; only a new delivery is worth waking up for.
                _arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }

            return taken;
        }

        public void PutBack(IEnumerable<GatewayDelivery> deliveries)
        {
            lock (_sync)
            {
                _buffer.InsertRange(0, deliveries.Select(d => (d, clock())));
                _arrived.TrySetResult();
            }
        }

        public List<GatewayDelivery> TakeOlderThan(DateTime receivedBefore)
        {
            lock (_sync)
            {
                var old = _buffer.Where(b => b.ReceivedAt <= receivedBefore).Select(b => b.Delivery).ToList();

                _buffer.RemoveAll(b => b.ReceivedAt <= receivedBefore);

                if (_buffer.Count == 0)
                    _arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                return old;
            }
        }

        public Task WaitForDeliveryAsync(TimeSpan timeout, CancellationToken cancellationToken)
        {
            Task arrived;

            lock (_sync)
                arrived = _arrived.Task;

            return arrived.WaitAsync(timeout, cancellationToken).ContinueWith(t =>
            {
                if (t.IsCanceled)
                    throw new OperationCanceledException(cancellationToken);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }
}
