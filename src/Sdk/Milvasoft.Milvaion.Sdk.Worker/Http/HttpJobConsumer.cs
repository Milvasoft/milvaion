using Microsoft.Extensions.Options;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Persistence;
using Milvasoft.Milvaion.Sdk.Worker.RabbitMQ;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace Milvasoft.Milvaion.Sdk.Worker.Http;

/// <summary>
/// A job leased from the gateway.
/// </summary>
internal sealed class HttpJobDelivery(GatewayJob job) : JobDelivery
{
    public GatewayJob Job { get; } = job;

    /// <summary>Whether the gateway has been told the outcome. A retry and a dead letter settle the job themselves.</summary>
    public bool Settled { get; set; }

    public override ReadOnlyMemory<byte> Body { get; } = Encoding.UTF8.GetBytes(job.Body ?? string.Empty);

    public override Guid CorrelationId => Job.OccurrenceId;

    public override int RetryCount => Job.RetryCount;

    public override bool Redelivered => Job.Redelivered;
}

/// <summary>
/// Leases jobs from the API's worker gateway with long polls. One consumer per worker instance, for every job type.
/// </summary>
/// <remarks>
/// A job is leased only when the instance has a free slot, and types at their own limit are left out of the request.
/// Leases are renewed while their jobs run; a worker that dies stops renewing, and the API delivers its jobs again.
/// A retry is scheduled by the API, so a failed job holds no slot while it waits.
/// </remarks>
public sealed class HttpJobConsumer : JobConsumer
{
    // The gateway hands out at most 100 per request.
    private const int _maxJobsPerRequest = 100;

    private static readonly TimeSpan _errorDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _minimumPollTime = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _renewalStep = TimeSpan.FromMilliseconds(250);

    private readonly WorkerGatewayClient _client;
    private readonly Dictionary<string, SemaphoreSlim> _jobTypeSlots;
    private readonly ConcurrentDictionary<long, HttpJobDelivery> _held = new();
    private readonly ConcurrentDictionary<Guid, (Guid JobId, DateTime Until)> _waitingRetries = new();
    private SemaphoreSlim _slots;
    private int _running;
    private volatile int _leaseSeconds = 60;

    /// <summary>
    /// Initializes a new instance of the <see cref="HttpJobConsumer"/> class.
    /// </summary>
    public HttpJobConsumer(IServiceProvider serviceProvider,
                           IOptions<WorkerOptions> options,
                           IOptions<JobConsumerOptions> jobConsumerOptions,
                           IMilvaLogger logger,
                           WorkerGatewayClient client,
                           OutboxService outboxService = null) : base(serviceProvider, options, jobConsumerOptions, logger, outboxService)
    {
        _client = client;
        _jobTypeSlots = _jobConfigs.ToDictionary(c => c.Key, c => new SemaphoreSlim(Math.Max(1, c.Value.MaxParallelJobs)), StringComparer.OrdinalIgnoreCase);
    }

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var maxParallelJobs = _options.MaxParallelJobs;

        if (maxParallelJobs <= 0)
            throw new InvalidOperationException($"MaxParallelJobs must be greater than zero but was {maxParallelJobs}. Set Worker:MaxParallelJobs.");

        _slots = new SemaphoreSlim(maxParallelJobs, maxParallelJobs);

        // Outlives the stopping token: jobs that finish during shutdown still need their leases.
        using var stopRenewing = new CancellationTokenSource();

        var renewing = Task.Run(() => RenewLoopAsync(stopRenewing.Token), CancellationToken.None);

        _logger?.Information("Worker {InstanceId} leasing jobs over HTTP. MaxParallelJobs: {MaxParallel}", _options.InstanceId, maxParallelJobs);

        try
        {
            await _client.WaitUntilRegisteredAsync(stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
                await LeaseOnceAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
        finally
        {
            await WaitForRunningJobsAsync();
            await stopRenewing.CancelAsync();
            await renewing;
        }
    }

    private async Task LeaseOnceAsync(CancellationToken stoppingToken)
    {
        await _slots.WaitAsync(stoppingToken);

        var taken = 1;

        while (taken < _maxJobsPerRequest && _slots.Wait(0))
            taken++;

        try
        {
            var watch = Stopwatch.StartNew();
            var full = _jobTypeSlots.Where(s => s.Value.CurrentCount == 0).Select(s => s.Key).ToList();
            var response = await _client.LeaseAsync(taken, full, stoppingToken);

            if (response.LeaseSeconds > 0)
                _leaseSeconds = response.LeaseSeconds;

            foreach (var job in response.Jobs)
            {
                taken--;

                Start(new HttpJobDelivery(job), stoppingToken);
            }

            // The API answers at once while it shuts down.
            if (response.Jobs.Count == 0 && watch.Elapsed < _minimumPollTime)
                await Task.Delay(_minimumPollTime, stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger?.Warning(ex, "Worker {InstanceId} could not lease jobs. Trying again in {Delay}s.", _options.InstanceId, _errorDelay.TotalSeconds);

            await Task.Delay(_errorDelay, stoppingToken);
        }
        finally
        {
            if (taken > 0)
                _slots.Release(taken);
        }
    }

    /// <summary>
    /// Runs a leased job. Its instance slot is already taken.
    /// </summary>
    private void Start(HttpJobDelivery delivery, CancellationToken stoppingToken)
    {
        // A lease that expired while its job still runs here (the API or its database was away for longer than a lease)
        // is handed out again, usually to this same instance. Starting it beside the running attempt executed the body
        // twice at once. The running attempt takes over the new lease instead, renews it and settles with it. Found by
        // the failure-injection suite.
        if (_held.TryGetValue(delivery.Job.Id, out var running) && !running.Settled)
        {
            running.Job.LeaseId = delivery.Job.LeaseId;

            _logger?.Warning("Job message {Id} (OccurrenceId: {OccurrenceId}) was delivered again while it still runs here. Keeping the running attempt under the new lease.", delivery.Job.Id, delivery.CorrelationId);

            _slots.Release();

            return;
        }

        _held[delivery.Job.Id] = delivery;
        _waitingRetries.TryRemove(delivery.CorrelationId, out _);

        Interlocked.Increment(ref _running);

        _ = Task.Run(async () =>
        {
            SemaphoreSlim typeSlot = null;

            try
            {
                var slot = GetJobType(delivery) is { } jobType ? _jobTypeSlots.GetValueOrDefault(jobType) : null;

                if (slot != null && !slot.Wait(0))
                {
                    // More jobs of one type arrived in one answer than may run. The next request leaves the type out.
                    await NackAsync(delivery, _logger, delivery.CorrelationId, requeue: true);

                    return;
                }

                typeSlot = slot;

                await ProcessMessageAsync(delivery, stoppingToken);
            }
            catch (Exception ex)
            {
                _logger?.Error(ex, "Job message {Id} failed", delivery.Job.Id);
            }
            finally
            {
                _held.TryRemove(KeyValuePair.Create(delivery.Job.Id, delivery));
                typeSlot?.Release();
                _slots.Release();
                Interlocked.Decrement(ref _running);
            }
        }, CancellationToken.None);
    }

    private static string GetJobType(HttpJobDelivery delivery)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(delivery.Body);

            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Name.Equals("jobNameInWorker", StringComparison.OrdinalIgnoreCase))
                    return property.Value.GetString();
            }
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
        {
            // ProcessMessageAsync rejects it.
        }

        return null;
    }

    /// <summary>
    /// Stops the runs whose leases the API says are gone: the job has been handed out again, perhaps to another instance.
    /// </summary>
    /// <remarks>
    /// Fencing: the API refuses the settle and the status updates of such a run, so it is cancelled like a user cancellation
    /// and nothing settles it. A run whose lease was replaced meanwhile (delivered again to this instance, see
    /// <see cref="Start"/>) keeps running under its new lease.
    /// </remarks>
    private void LoseLeases(List<(HttpJobDelivery Delivery, Guid LeaseId)> sent, HashSet<long> lost)
    {
        foreach (var (delivery, leaseId) in sent)
        {
            if (!lost.Contains(delivery.Job.Id) || delivery.Settled || delivery.Job.LeaseId != leaseId
                || !_held.TryGetValue(delivery.Job.Id, out var current) || !ReferenceEquals(current, delivery))
            {
                continue;
            }

            delivery.Settled = true;

            _logger?.Warning("Lost the lease of job message {Id} (OccurrenceId: {OccurrenceId}) to another instance. Cancelling its run.", delivery.Job.Id, delivery.CorrelationId);

            CancellationListenerService.TryCancel(delivery.CorrelationId);
        }
    }

    private async Task RenewLoopAsync(CancellationToken cancellationToken)
    {
        var lastRetryHeartbeat = DateTime.UtcNow;
        var lastRenewal = Stopwatch.StartNew();

        try
        {
            while (true)
            {
                // Short steps: the lease time is only known from the first answer on and may be much shorter than assumed.
                await Task.Delay(_renewalStep, cancellationToken);

                var held = _held.Values.Where(d => !d.Settled).ToList();

                if (held.Count == 0)
                {
                    lastRenewal.Restart();
                }
                else if (lastRenewal.Elapsed >= TimeSpan.FromSeconds(_leaseSeconds / 3.0))
                {
                    lastRenewal.Restart();

                    try
                    {
                        foreach (var chunk in held.Chunk(500))
                        {
                            var sent = chunk.Select(d => (Delivery: d, d.Job.LeaseId)).ToList();
                            var response = await _client.RenewAsync([.. sent.Select(s => new GatewayLease { Id = s.Delivery.Job.Id, LeaseId = s.LeaseId })], cancellationToken);

                            if (response.Lost.Count > 0)
                                LoseLeases(sent, [.. response.Lost]);
                            else if (response.Renewed < chunk.Count(d => !d.Settled && _held.ContainsKey(d.Job.Id)))
                                _logger?.Warning("Worker {InstanceId} lost the lease of a running job. The API delivers it again.", _options.InstanceId);
                        }
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger?.Warning(ex, "Worker {InstanceId} could not renew its leases", _options.InstanceId);
                    }
                }

                var interval = _options.Heartbeat?.JobHeartbeatIntervalSeconds ?? 60;

                if (interval > 0 && DateTime.UtcNow - lastRetryHeartbeat >= TimeSpan.FromSeconds(interval))
                {
                    lastRetryHeartbeat = DateTime.UtcNow;

                    await SendRetryHeartbeatsAsync();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopped.
        }
    }

    /// <summary>
    /// Keeps occurrences that wait for their retry from being taken for zombies: they are Running, but no attempt sends their heartbeat.
    /// </summary>
    private async Task SendRetryHeartbeatsAsync()
    {
        foreach (var (occurrenceId, (jobId, until)) in _waitingRetries)
        {
            if (until <= DateTime.UtcNow)
            {
                _waitingRetries.TryRemove(occurrenceId, out _);
                continue;
            }

            try
            {
                if (_outboxService != null)
                    await _outboxService.PublishJobHeartbeatAsync(occurrenceId, jobId, _options.WorkerId, _options.InstanceId, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger?.Debug(ex, "Heartbeat for waiting retry {OccurrenceId} failed (non-critical)", occurrenceId);
            }
        }
    }

    private async Task WaitForRunningJobsAsync()
    {
        var deadline = DateTime.UtcNow + _shutdownTimeout;

        while (Volatile.Read(ref _running) > 0 && DateTime.UtcNow < deadline)
            await Task.Delay(50);

        if (Volatile.Read(ref _running) > 0)
            _logger?.Warning("Worker {InstanceId} gave up waiting for {Count} running job(s). The API delivers them again.", _options.InstanceId, _running);
    }

    #region Settlement

    private protected override Task AckAsync(JobDelivery delivery, IMilvaLogger logger, Guid jobId)
        => SettleAsync((HttpJobDelivery)delivery, new GatewaySettleRequest { Settlement = GatewaySettlement.Ack });

    private protected override Task NackAsync(JobDelivery delivery, IMilvaLogger logger, Guid correlationId, bool requeue = false)
        => SettleAsync((HttpJobDelivery)delivery, requeue
            ? new GatewaySettleRequest { Settlement = GatewaySettlement.Requeue }
            : new GatewaySettleRequest { Settlement = GatewaySettlement.DeadLetter, RetryCount = delivery.RetryCount, Exception = "The worker rejected the message." });

    private protected override async Task RetryAsync(JobDelivery delivery, ScheduledJob job, Guid correlationId, int newRetryCount, int maxRetries, int delaySeconds, CancellationToken cancellationToken)
    {
        _waitingRetries[correlationId] = (job.Id, DateTime.UtcNow.AddSeconds(delaySeconds));

        await SettleAsync((HttpJobDelivery)delivery, new GatewaySettleRequest
        {
            Settlement = GatewaySettlement.Retry,
            RetryCount = newRetryCount,
            MaxRetries = maxRetries,
            DelaySeconds = delaySeconds
        });
    }

    private protected override async Task PublishToDeadLetterAsync(DlqJobMessage message, Guid correlationId, int retryCount, int maxRetries, CancellationToken cancellationToken)
    {
        // The API keeps the job data it has, with its secret references, so only the failure is sent.
        var delivery = _held.Values.FirstOrDefault(d => d.CorrelationId == correlationId && !d.Settled);

        if (delivery == null)
        {
            _logger?.Warning("Job {JobId} could not be dead-lettered: it is not leased any more (OccurrenceId: {OccurrenceId})", message.Id, correlationId);

            return;
        }

        await SettleAsync(delivery, new GatewaySettleRequest
        {
            Settlement = GatewaySettlement.DeadLetter,
            RetryCount = retryCount,
            MaxRetries = maxRetries,
            Exception = message.Exception,
            Status = message.Status
        });
    }

    private async Task SettleAsync(HttpJobDelivery delivery, GatewaySettleRequest request)
    {
        if (delivery.Settled)
            return;

        request.Id = delivery.Job.Id;
        request.LeaseId = delivery.Job.LeaseId;

        try
        {
            // Not cancelled by shutdown: the outcome has to reach the API.
            if (!await _client.SettleAsync(request, CancellationToken.None))
                _logger?.Warning("Job message {Id} was settled after its lease had been lost. The API delivers it again.", delivery.Job.Id);
        }
        catch (Exception ex)
        {
            _logger?.Error(ex, "Could not settle job message {Id} ({Settlement}). The API delivers it again when its lease expires.", delivery.Job.Id, request.Settlement);
        }

        // Also after a failure: nothing renews the lease any more.
        delivery.Settled = true;
    }

    #endregion

    /// <inheritdoc/>
    public override void Dispose()
    {
        _slots?.Dispose();

        foreach (var slot in _jobTypeSlots.Values)
            slot.Dispose();

        base.Dispose();
    }
}
