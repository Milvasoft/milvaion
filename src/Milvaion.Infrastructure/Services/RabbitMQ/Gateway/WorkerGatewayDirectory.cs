using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.Infrastructure.Services.Postgres;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils.Kafka;
using Npgsql;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace Milvaion.Infrastructure.Services.RabbitMQ.Gateway;

/// <summary>
/// An occurrence a gateway worker may report on.
/// </summary>
public sealed record GatewayOccurrence(Guid Id, Guid JobId, JobOccurrenceStatus Status);

/// <summary>
/// The parts of the worker gateway that do not depend on the message transport: which key registered which worker, which
/// occurrences a worker may report on and which of them are cancelled. Kept in the application database.
/// </summary>
public interface IWorkerGatewayDirectory
{
    /// <summary>Binds the worker id to the key's project, as the HTTP gateway does.</summary>
    Task<GatewayRegistration> BindAsync(GatewayCaller caller, WorkerDiscoveryRequest registration, CancellationToken cancellationToken);

    /// <summary>Whether this key registered this worker in its project.</summary>
    Task<bool> IsRegisteredAsync(GatewayCaller caller, string workerId, CancellationToken cancellationToken);

    /// <summary>The occurrences of the list that are of the caller's project and of the worker.</summary>
    Task<Dictionary<Guid, GatewayOccurrence>> GetAllowedOccurrencesAsync(GatewayCaller caller, string workerId, List<Guid> occurrenceIds, CancellationToken cancellationToken);

    /// <summary>Occurrences to stop, waiting for one up to the request's time.</summary>
    Task<GatewayCancellationResponse> CancellationsAsync(GatewayCaller caller, GatewayCancellationRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// The <see cref="IWorkerGatewayDirectory"/> on the application database and the coordination signal bus (Redis Pub/Sub
/// or PostgreSQL NOTIFY), the same channel direct workers listen to for cancellations.
/// </summary>
public sealed partial class WorkerGatewayDirectory(NpgsqlDataSource dataSource,
                                                   ISignalBus signals,
                                                   IServiceScopeFactory scopeFactory,
                                                   IProjectContext projectContext,
                                                   IOptions<CoordinationOptions> coordinationOptions,
                                                   IHostApplicationLifetime lifetime,
                                                   IOptions<RedisOptions> redisOptions = null,
                                                   IWorkerProjectDirectory workerProjects = null) : IWorkerGatewayDirectory
{
    private const int _maxWaitSeconds = 30;

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex WorkerIdPattern();

    private string CancellationChannel => coordinationOptions.Value.Type == CoordinationType.Postgres
        ? PostgresJobCancellationService.ChannelName
        : (redisOptions?.Value ?? new RedisOptions()).CancellationChannel;

    /// <summary>
    /// Whether the worker id and instance id of a registration are acceptable.
    /// </summary>
    public static bool IsValid(WorkerDiscoveryRequest registration)
        => registration?.WorkerId != null && WorkerIdPattern().IsMatch(registration.WorkerId) && !string.IsNullOrWhiteSpace(registration.InstanceId);

    /// <inheritdoc/>
    public async Task<GatewayRegistration> BindAsync(GatewayCaller caller, WorkerDiscoveryRequest registration, CancellationToken cancellationToken)
    {
        if (!IsValid(registration))
            return GatewayRegistration.InvalidWorkerId;

        var key = registration.WorkerId.ToLowerInvariant();

        // Same rule as WorkerGatewayService: a worker id belongs to one project until the keys of that project are revoked.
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
            return GatewayRegistration.TakenByAnotherProject;

        workerProjects?.Invalidate();

        return GatewayRegistration.Registered;
    }

    /// <inheritdoc/>
    public async Task<bool> IsRegisteredAsync(GatewayCaller caller, string workerId, CancellationToken cancellationToken)
        => !string.IsNullOrEmpty(workerId) && await dataSource.ScalarAsync<bool>("""
            SELECT EXISTS (SELECT 1 FROM "WorkerGatewayRegistrations" WHERE "WorkerId" = @worker AND "ApiKeyId" = @key AND "ProjectId" = @project)
            """, cancellationToken, ("worker", workerId.ToLowerInvariant()), ("key", caller.ApiKeyId), ("project", caller.ProjectId));

    /// <inheritdoc/>
    public async Task<Dictionary<Guid, GatewayOccurrence>> GetAllowedOccurrencesAsync(GatewayCaller caller, string workerId, List<Guid> occurrenceIds, CancellationToken cancellationToken)
    {
        if (occurrenceIds.Count == 0)
            return [];

        using var system = projectContext.EnterSystemScope();

        await using var scope = scopeFactory.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var occurrences = await dbContext.JobOccurrences
                                         .AsNoTracking()
                                         .Where(o => occurrenceIds.Contains(o.Id) && o.ProjectId == caller.ProjectId)
                                         .Select(o => new { o.Id, o.JobId, o.Status, o.WorkerId, JobWorkerId = o.Job.WorkerId, o.Job.RoutingPattern })
                                         .ToListAsync(cancellationToken);

        return occurrences.Where(o => string.Equals(o.WorkerId, workerId, StringComparison.OrdinalIgnoreCase)
                                      || string.Equals(KafkaTopicNames.ResolveWorkerId(o.JobWorkerId, o.RoutingPattern), workerId, StringComparison.OrdinalIgnoreCase))
                          .ToDictionary(o => o.Id, o => new GatewayOccurrence(o.Id, o.JobId, o.Status));
    }

    /// <inheritdoc/>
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
}
