using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.Infrastructure.Services.Messaging;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Utils.Kafka;
using Npgsql;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// The API key a gateway request came with.
/// </summary>
public sealed record GatewayCaller(int ApiKeyId, int ProjectId);

/// <summary>
/// Result of a worker registration.
/// </summary>
public enum GatewayRegistration
{
    /// <summary>Registered.</summary>
    Registered,

    /// <summary>The worker id has characters or a length that are not allowed.</summary>
    InvalidWorkerId,

    /// <summary>The worker id belongs to another project.</summary>
    TakenByAnotherProject
}

/// <summary>
/// Serves HTTP workers from the PostgreSQL transport. Every operation is limited to the caller's project and to a worker
/// that the same API key registered.
/// </summary>
public sealed partial class WorkerGatewayService(NpgsqlDataSource dataSource,
                                                 PostgresMessageQueue queue,
                                                 PostgresSignalBus queueSignals,
                                                 ISignalBus signals,
                                                 IServiceScopeFactory scopeFactory,
                                                 ISecretResolver secretResolver,
                                                 IProjectContext projectContext,
                                                 IOptions<PostgresTransportOptions> options,
                                                 IOptions<CoordinationOptions> coordinationOptions,
                                                 IHostApplicationLifetime lifetime,
                                                 ILoggerFactory loggerFactory,
                                                 IOptions<RedisOptions> redisOptions = null,
                                                 IAiJobConnectionExpander connectionExpander = null,
                                                 IConnectorJobExpander connectorExpander = null,
                                                 IWorkerProjectDirectory workerProjects = null) : IWorkerGatewayOperations
{
    private readonly JobMessageBodyBuilder _resolver = new(secretResolver, connectionExpander: connectionExpander, connectorExpander: connectorExpander);

    private const int _maxWaitSeconds = 30;
    private const int _maxJobs = 100;
    private const int _maxRetryDelaySeconds = 7 * 24 * 3600;

    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<WorkerGatewayService>();

    // The channel IJobCancellationService publishes on.
    private string CancellationChannel => coordinationOptions.Value.Type == CoordinationType.Postgres
        ? PostgresJobCancellationService.ChannelName
        : (redisOptions?.Value ?? new RedisOptions()).CancellationChannel;

    /// <inheritdoc/>
    public int LeaseSeconds => (int)queue.Lease.TotalSeconds;

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex WorkerIdPattern();

    /// <summary>
    /// Binds the worker to the key, declares its queue and passes the registration on.
    /// </summary>
    public async Task<GatewayRegistration> RegisterAsync(GatewayCaller caller, WorkerDiscoveryRequest registration, CancellationToken cancellationToken)
    {
        var workerId = registration?.WorkerId;

        // A queue that ended like a dead letter queue would be purged and never swept.
        if (workerId == null || !WorkerIdPattern().IsMatch(workerId) || workerId.EndsWith(PostgresMessageQueue.DeadSuffix, StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(registration.InstanceId))
        {
            return GatewayRegistration.InvalidWorkerId;
        }

        var key = workerId.ToLowerInvariant();

        // The worker registry and the routing patterns of jobs go by worker id alone, so an id belongs to one project.
        // Revoking the keys of the old project frees it.
        var bound = await dataSource.InLockedTransactionAsync($"worker_gateway:{key}", async connection =>
        {
            await using var command = connection.Command("""
                INSERT INTO "WorkerGatewayRegistrations" ("WorkerId", "ApiKeyId", "ProjectId")
                SELECT @worker, @key, @project
                WHERE NOT EXISTS (
                    SELECT 1 FROM "WorkerGatewayRegistrations" r JOIN "MilvaionApiKeys" k ON k."Id" = r."ApiKeyId"
                    WHERE r."WorkerId" = @worker AND r."ProjectId" <> @project AND k."RevokedAt" IS NULL)
                ON CONFLICT ("WorkerId", "ApiKeyId") DO UPDATE SET "ProjectId" = EXCLUDED."ProjectId", "RegisteredAt" = clock_timestamp()
                """, ("worker", key), ("key", caller.ApiKeyId), ("project", caller.ProjectId));

            return await command.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);

        if (bound == 0)
        {
            _logger.Warning("Api key {ApiKeyId} tried to register worker {WorkerId}, which belongs to another project", caller.ApiKeyId, workerId);

            return GatewayRegistration.TakenByAnotherProject;
        }

        workerProjects?.Invalidate();

        await queue.DeclareAsync([PostgresMessageQueue.JobQueue(caller.ProjectId, workerId)], cancellationToken);
        await PublishAsync(WorkerConstant.Queues.WorkerRegistration, registration, cancellationToken);

        return GatewayRegistration.Registered;
    }

    /// <summary>
    /// Whether this key registered this worker in its project.
    /// </summary>
    public async Task<bool> IsRegisteredAsync(GatewayCaller caller, string workerId, CancellationToken cancellationToken)
        => !string.IsNullOrEmpty(workerId) && await dataSource.ScalarAsync<bool>("""
            SELECT EXISTS (SELECT 1 FROM "WorkerGatewayRegistrations" WHERE "WorkerId" = @worker AND "ApiKeyId" = @key AND "ProjectId" = @project)
            """, cancellationToken, ("worker", workerId.ToLowerInvariant()), ("key", caller.ApiKeyId), ("project", caller.ProjectId));

    /// <summary>
    /// Passes a heartbeat on.
    /// </summary>
    public Task HeartbeatAsync(WorkerHeartbeatMessage heartbeat, CancellationToken cancellationToken)
        => PublishAsync(WorkerConstant.Queues.WorkerHeartbeat, heartbeat, cancellationToken);

    /// <summary>
    /// Passes a status update on if its occurrence is the worker's and its instance has not lost the job's lease to another instance.
    /// </summary>
    public async Task<int> StatusAsync(GatewayCaller caller, JobStatusUpdateMessage message, CancellationToken cancellationToken)
    {
        var allowed = await GetAllowedOccurrencesAsync(caller, message.WorkerId, [message.OccurrenceId], cancellationToken);

        if (!allowed.TryGetValue(message.OccurrenceId, out var occurrence))
            return 0;

        if ((await GetFencedAsync(caller, message.WorkerId, [message], cancellationToken)).Count > 0)
            return 0;

        // Counters and the running flag go by job id, so it has to be the occurrence's own.
        message.JobId = occurrence.JobId;

        await PublishAsync(WorkerConstant.Queues.StatusUpdates, message, cancellationToken);

        return 1;
    }

    /// <summary>
    /// Passes the status updates on whose occurrences are the worker's, in one write. Updates of an instance that lost the
    /// job's lease to another instance are left out.
    /// </summary>
    public async Task<int> StatusesAsync(GatewayCaller caller, string workerId, List<JobStatusUpdateMessage> messages, CancellationToken cancellationToken)
    {
        var allowed = await GetAllowedOccurrencesAsync(caller, workerId, [.. messages.Select(m => m.OccurrenceId).Distinct()], cancellationToken);
        var fenced = await GetFencedAsync(caller, workerId, [.. messages.Where(m => allowed.ContainsKey(m.OccurrenceId))], cancellationToken);
        var accepted = new List<byte[]>();

        foreach (var message in messages)
        {
            if (!allowed.TryGetValue(message.OccurrenceId, out var occurrence) || IsFenced(fenced, message))
                continue;

            // Counters and the running flag go by job id, so it has to be the occurrence's own.
            message.JobId = occurrence.JobId;
            accepted.Add(JsonSerializer.SerializeToUtf8Bytes(message));
        }

        if (accepted.Count > 0 && await queue.PublishManyAsync(WorkerConstant.Queues.StatusUpdates, [.. accepted], cancellationToken) == 0)
            throw new InvalidOperationException($"Queue '{WorkerConstant.Queues.StatusUpdates}' is not declared.");

        return accepted.Count;
    }

    /// <summary>
    /// Passes the log entries on whose occurrences are the worker's.
    /// </summary>
    public async Task<int> LogsAsync(GatewayCaller caller, string workerId, List<WorkerLogMessage> logs, CancellationToken cancellationToken)
    {
        var allowed = await GetAllowedOccurrencesAsync(caller, workerId, [.. logs.Where(l => l?.Log != null).Select(l => l.OccurrenceId).Distinct()], cancellationToken);
        var accepted = logs.Where(l => l?.Log != null && allowed.ContainsKey(l.OccurrenceId)).ToList();

        if (accepted.Count > 0)
            await PublishAsync(WorkerConstant.Queues.WorkerLogs, new WorkerLogBatchMessage { Logs = accepted }, cancellationToken);

        return accepted.Count;
    }

    /// <summary>
    /// Hands out jobs, waiting for one if there is none.
    /// </summary>
    public async Task<GatewayLeaseResponse> LeaseAsync(GatewayCaller caller, GatewayLeaseRequest request, CancellationToken cancellationToken)
    {
        var jobQueue = PostgresMessageQueue.JobQueue(caller.ProjectId, request.WorkerId);
        var response = new GatewayLeaseResponse { LeaseSeconds = (int)queue.Lease.TotalSeconds };

        // An instance that shuts down must not hold its long polls open.
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.ApplicationStopping);
        using var wake = new SemaphoreSlim(0, 1);

        await using var subscription = await queueSignals.SubscribeAsync(PostgresMessageQueue.ChannelName, payload =>
        {
            if (payload == null || payload == jobQueue)
                Release(wake);
        }, cancellationToken);

        var deadline = DateTime.UtcNow.AddSeconds(Math.Clamp(request.WaitSeconds, 0, _maxWaitSeconds));
        var poll = TimeSpan.FromMilliseconds(Math.Max(50, options.Value.PollIntervalMs));

        while (true)
        {
            // Not cancelled: a claim that commits while its caller gives up would stay leased until the lease expires.
            var messages = await queue.ClaimAsync(jobQueue, Math.Clamp(request.MaxJobs, 1, _maxJobs), CancellationToken.None, request.ExcludedJobTypes, request.InstanceId);

            if (messages.Count > 0)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    // Nobody is left to receive them.
                    await queue.RequeueAsync(messages, TimeSpan.Zero, CancellationToken.None);

                    return response;
                }

                var stale = await GetStaleAsync(caller, messages);

                foreach (var message in messages)
                {
                    if (stale.Contains(message.Id))
                    {
                        // Cancelled, or given up on by the zombie detector while it waited: running it now would do work
                        // nobody waits for any more (a workflow run that already failed, a schedule days old).
                        _logger.Information("Dropped job message {MessageId} of occurrence {OccurrenceId}: the occurrence was closed while it waited in the queue", message.Id, message.CorrelationId);
                        await queue.AckAsync(message, CancellationToken.None);
                        continue;
                    }

                    if (await HandOutAsync(caller, message) is { } job)
                        response.Jobs.Add(job);
                }

                if (response.Jobs.Count > 0)
                    return response;
            }

            var left = deadline - DateTime.UtcNow;

            if (left <= TimeSpan.Zero || waiting.IsCancellationRequested)
                return response;

            try
            {
                await wake.WaitAsync(left < poll ? left : poll, waiting.Token);
            }
            catch (OperationCanceledException)
            {
                return response;
            }
        }
    }

    /// <summary>
    /// Renews leases of the worker's queue, and names those that are not held any more, so their runs can be stopped.
    /// </summary>
    public async Task<GatewayRenewResponse> RenewAsync(GatewayCaller caller, GatewayRenewRequest request, CancellationToken cancellationToken)
    {
        var renewed = (await queue.RenewHeldAsync([.. request.Leases.Select(l => (l.Id, l.LeaseId))], PostgresMessageQueue.JobQueue(caller.ProjectId, request.WorkerId), cancellationToken)).ToHashSet();

        return new GatewayRenewResponse { Renewed = renewed.Count, Lost = [.. request.Leases.Where(l => !renewed.Contains((l.Id, l.LeaseId))).Select(l => l.Id).Distinct()] };
    }

    /// <summary>
    /// Settles a leased job.
    /// </summary>
    /// <returns>False if the lease is not held, for example because it expired.</returns>
    public async Task<bool> SettleAsync(GatewayCaller caller, GatewaySettleRequest request, CancellationToken cancellationToken)
    {
        // Reading through the worker's own queue is what keeps a key away from other queues' messages.
        var message = await queue.GetLeasedAsync(PostgresMessageQueue.JobQueue(caller.ProjectId, request.WorkerId), request.Id, request.LeaseId, cancellationToken);

        if (message == null)
            return false;

        var headers = new Dictionary<string, string>
        {
            [KafkaHeaderNames.RetryCount] = Math.Max(0, request.RetryCount).ToString(CultureInfo.InvariantCulture),
            [KafkaHeaderNames.MaxRetries] = Math.Max(0, request.MaxRetries).ToString(CultureInfo.InvariantCulture)
        };

        return request.Settlement switch
        {
            GatewaySettlement.Ack => await queue.AckAsync(message, cancellationToken),
            GatewaySettlement.Requeue => await queue.RequeueAsync([message], TimeSpan.Zero, cancellationToken) == 1,
            GatewaySettlement.Retry => await queue.RetryAsync(message, headers, TimeSpan.FromSeconds(Math.Clamp(request.DelaySeconds, 0, _maxRetryDelaySeconds)), cancellationToken),
            GatewaySettlement.DeadLetter => await queue.DeadLetterAsync(message, request.Exception, (int)request.Status, headers, cancellationToken),
            _ => false
        };
    }

    /// <summary>
    /// Occurrences to stop: those of the request that are cancelled, or one that is cancelled while waiting.
    /// </summary>
    /// <remarks>
    /// The database is asked rather than the signal alone, so a cancellation between two polls is not lost.
    /// </remarks>
    public async Task<GatewayCancellationResponse> CancellationsAsync(GatewayCaller caller, GatewayCancellationRequest request, CancellationToken cancellationToken)
    {
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.ApplicationStopping);
        var signalled = Channel.CreateUnbounded<Guid>();
        var candidates = new List<Guid>(request.OccurrenceIds ?? []);

        await using var subscription = await signals.SubscribeAsync(CancellationChannel, payload =>
        {
            if (TryReadOccurrenceId(payload, out var occurrenceId))
                signalled.Writer.TryWrite(occurrenceId);
        }, cancellationToken);

        var deadline = DateTime.UtcNow.AddSeconds(Math.Clamp(request.WaitSeconds, 0, _maxWaitSeconds));

        while (true)
        {
            var cancelled = (await GetAllowedOccurrencesAsync(caller, request.WorkerId, candidates, cancellationToken)).Values
                .Where(o => o.Status == JobOccurrenceStatus.Cancelled)
                .Select(o => o.Id)
                .ToList();

            var left = deadline - DateTime.UtcNow;

            if (cancelled.Count > 0 || left <= TimeSpan.Zero || waiting.IsCancellationRequested)
                return new GatewayCancellationResponse { OccurrenceIds = cancelled };

            try
            {
                // The signal may be about another worker's job; the query above decides.
                candidates.Add(await signalled.Reader.ReadAsync(waiting.Token).AsTask().WaitAsync(left, waiting.Token));
            }
            catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
            {
                return new GatewayCancellationResponse();
            }
        }
    }

    private async Task<GatewayJob> HandOutAsync(GatewayCaller caller, PostgresMessage message)
    {
        try
        {
            var occurrenceId = Guid.TryParse(message.CorrelationId, out var id) ? id : Guid.Empty;
            var body = await PostgresJobPublisher.ResolveAsync(message.Body, occurrenceId, caller.ProjectId, _resolver, CancellationToken.None);

            return new GatewayJob
            {
                Id = message.Id,
                LeaseId = message.LeaseId,
                OccurrenceId = occurrenceId,
                RetryCount = MessageHeaderValues.GetInt(message.Headers, KafkaHeaderNames.RetryCount) ?? 0,
                Redelivered = message.DeliveryCount > 1,
                Body = Encoding.UTF8.GetString(body)
            };
        }
        catch (SecretResolutionException ex)
        {
            _logger.Warning("Job message {MessageId} was not handed out: {Reason}", message.Id, ex.Message);

            await FailAsync(message, ex.Message);

            return null;
        }
        catch (Exception ex)
        {
            // For example a secret store that does not answer. The delivery counts, so it ends after MaxDeliveries.
            _logger.Error(ex, "Job message {MessageId} could not be handed out", message.Id);

            return null;
        }
    }

    private async Task FailAsync(PostgresMessage message, string exception)
    {
        if (Guid.TryParse(message.CorrelationId, out var occurrenceId) && Guid.TryParse(message.MessageId, out var jobId))
        {
            await PublishAsync(WorkerConstant.Queues.StatusUpdates, new JobStatusUpdateMessage
            {
                OccurrenceId = occurrenceId,
                JobId = jobId,
                Status = JobOccurrenceStatus.Failed,
                EndTime = DateTime.UtcNow,
                Exception = exception,
                MessageTimestamp = DateTime.UtcNow
            }, CancellationToken.None);
        }

        await queue.DeadLetterAsync(message, exception, (int)JobOccurrenceStatus.Failed, new Dictionary<string, string> { [KafkaHeaderNames.MaxRetries] = "0" }, CancellationToken.None);
    }

    /// <summary>
    /// Claimed messages whose occurrence was closed before any worker started it: cancelled while waiting, or marked
    /// Unknown by the zombie detector because it waited too long. Their message stayed in the queue; handing it out now
    /// would run work that was already reported as failed.
    /// </summary>
    private async Task<HashSet<long>> GetStaleAsync(GatewayCaller caller, List<PostgresMessage> messages)
    {
        var byOccurrence = messages.Where(m => Guid.TryParse(m.CorrelationId, out _))
                                   .GroupBy(m => Guid.Parse(m.CorrelationId))
                                   .ToDictionary(g => g.Key, g => g.Select(m => m.Id).ToList());

        if (byOccurrence.Count == 0)
            return [];

        try
        {
            using var system = projectContext.EnterSystemScope();

            await using var scope = scopeFactory.CreateAsyncScope();

            var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();
            var ids = byOccurrence.Keys.ToList();

            var closed = await dbContext.JobOccurrences
                                        .AsNoTracking()
                                        .Where(o => ids.Contains(o.Id)
                                                    && o.ProjectId == caller.ProjectId
                                                    && o.StartTime == null
                                                    && (o.Status == JobOccurrenceStatus.Cancelled || o.Status == JobOccurrenceStatus.Unknown))
                                        .Select(o => o.Id)
                                        .ToListAsync(CancellationToken.None);

            return [.. closed.SelectMany(id => byOccurrence[id])];
        }
        catch (Exception ex)
        {
            // Not knowing is not a reason to hold the jobs back: they are handed out as before.
            _logger.Warning(ex, "Could not check the occurrences of claimed job messages; handing them out unchecked");

            return [];
        }
    }

    private async Task<Dictionary<Guid, OccurrenceInfo>> GetAllowedOccurrencesAsync(GatewayCaller caller, string workerId, List<Guid> occurrenceIds, CancellationToken cancellationToken)
    {
        if (occurrenceIds.Count == 0)
            return [];

        // The project is checked below on every row, so the query does not depend on how the request resolved its project.
        using var system = projectContext.EnterSystemScope();

        await using var scope = scopeFactory.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var occurrences = await dbContext.JobOccurrences
                                         .AsNoTracking()
                                         .Where(o => occurrenceIds.Contains(o.Id) && o.ProjectId == caller.ProjectId)
                                         .Select(o => new OccurrenceInfo(o.Id, o.JobId, o.Status, o.WorkerId, o.Job.WorkerId, o.Job.RoutingPattern))
                                         .ToListAsync(cancellationToken);

        return occurrences.Where(o => string.Equals(o.WorkerId, workerId, StringComparison.OrdinalIgnoreCase)
                                      || string.Equals(KafkaTopicNames.ResolveWorkerId(o.JobWorkerId, o.RoutingPattern), workerId, StringComparison.OrdinalIgnoreCase))
                          .ToDictionary(o => o.Id);
    }

    /// <summary>
    /// Fencing: status updates of an instance whose lease of the job another instance holds now, or took over after it expired.
    /// Updates without an instance id come from workers that do not send one with their leases either, and are not fenced.
    /// </summary>
    private async Task<HashSet<(string OccurrenceId, string InstanceId)>> GetFencedAsync(GatewayCaller caller, string workerId, List<JobStatusUpdateMessage> messages, CancellationToken cancellationToken)
    {
        var reports = messages.Where(m => !string.IsNullOrEmpty(m.InstanceId)).Select(m => (m.OccurrenceId, m.InstanceId)).Distinct().ToList();

        if (reports.Count == 0 || string.IsNullOrEmpty(workerId))
            return [];

        var fenced = await queue.GetFencedAsync(PostgresMessageQueue.JobQueue(caller.ProjectId, workerId), reports, cancellationToken);

        foreach (var (occurrenceId, instanceId) in fenced)
            _logger.Warning("Refused status updates of worker instance {InstanceId} for occurrence {OccurrenceId}: another instance holds or took over the job's lease", instanceId, occurrenceId);

        return fenced;
    }

    private static bool IsFenced(HashSet<(string OccurrenceId, string InstanceId)> fenced, JobStatusUpdateMessage message)
        => fenced.Count > 0 && !string.IsNullOrEmpty(message.InstanceId) && fenced.Contains((message.OccurrenceId.ToString(), message.InstanceId));

    private async Task PublishAsync<T>(string queueName, T message, CancellationToken cancellationToken)
    {
        if (!await queue.PublishAsync(queueName, JsonSerializer.SerializeToUtf8Bytes(message), new Dictionary<string, string>(), null, null, 0, cancellationToken))
            throw new InvalidOperationException($"Queue '{queueName}' is not declared.");
    }

    private static bool TryReadOccurrenceId(string payload, out Guid occurrenceId)
    {
        occurrenceId = Guid.Empty;

        if (string.IsNullOrEmpty(payload) || payload[0] != '{')
            return false;

        try
        {
            using var document = JsonDocument.Parse(payload);

            return document.RootElement.TryGetProperty("OccurrenceId", out var value) && Guid.TryParse(value.GetString(), out occurrenceId);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void Release(SemaphoreSlim semaphore)
    {
        try
        {
            semaphore.Release();
        }
        catch (Exception ex) when (ex is SemaphoreFullException or ObjectDisposedException)
        {
            // Already signalled, or the request has ended.
        }
    }

    private sealed record OccurrenceInfo(Guid Id, Guid JobId, JobOccurrenceStatus Status, string WorkerId, string JobWorkerId, string RoutingPattern);
}
