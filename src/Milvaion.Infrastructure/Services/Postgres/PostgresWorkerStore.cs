using Microsoft.Extensions.Logging;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Infrastructure.Services.Coordination;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using Npgsql;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// PostgreSQL worker registry. An instance without a heartbeat expires; its worker's metadata is kept longer, so a heartbeat
/// after an outage brings the worker back. Project visibility is the same as on Redis.
/// </summary>
public class PostgresWorkerStore(NpgsqlDataSource dataSource, PostgresOutageGuard outage, ILoggerFactory loggerFactory, IProjectContext projectContext = null, IWorkerProjectDirectory workerProjects = null) : IWorkerStore
{
    private static readonly TimeSpan _instanceTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan _metadataTtl = TimeSpan.FromDays(7);
    private static readonly TimeSpan _workerJobCountTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan _instanceJobCountTtl = TimeSpan.FromHours(1);

    // Instance id of the counters kept for the whole worker.
    private const string _workerLevel = "";

    private const string _addCountSql = """
        INSERT INTO "CoordinationJobCounts" AS c ("WorkerId", "InstanceId", "JobType", "Count", "ExpiresAt")
        VALUES (@worker, @instance, @type, GREATEST(0, @delta), clock_timestamp() + @ttl)
        ON CONFLICT ("WorkerId", "InstanceId", "JobType") DO UPDATE SET
            "Count" = GREATEST(0, CASE WHEN c."ExpiresAt" > clock_timestamp() THEN c."Count" ELSE 0 END + @delta),
            "ExpiresAt" = EXCLUDED."ExpiresAt"
        """;

    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<PostgresWorkerStore>();


    /// <inheritdoc/>
    public Task<bool> RegisterWorkerAsync(WorkerDiscoveryRequest registration, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(async () =>
    {
        await dataSource.ExecuteAsync("""
            INSERT INTO "CoordinationWorkers" AS w ("WorkerId", "Data", "RegisteredAt", "ExpiresAt")
            VALUES (@worker, @data, clock_timestamp(), clock_timestamp() + @metadataTtl)
            ON CONFLICT ("WorkerId") DO UPDATE SET
                "Data" = EXCLUDED."Data",
                "RegisteredAt" = CASE WHEN w."ExpiresAt" > clock_timestamp() THEN w."RegisteredAt" ELSE EXCLUDED."RegisteredAt" END,
                "ExpiresAt" = EXCLUDED."ExpiresAt"
            """, cancellationToken, ("worker", registration.WorkerId), ("data", JsonSerializer.Serialize(registration)), ("metadataTtl", _metadataTtl));

        await dataSource.ExecuteAsync("""
            INSERT INTO "CoordinationWorkerInstances" AS i ("WorkerId", "InstanceId", "HostName", "IpAddress", "LastHeartbeat", "RegisteredAt", "ExpiresAt")
            VALUES (@worker, @instance, @host, @ip, clock_timestamp(), clock_timestamp(), clock_timestamp() + @instanceTtl)
            ON CONFLICT ("WorkerId", "InstanceId") DO UPDATE SET
                "HostName" = EXCLUDED."HostName", "IpAddress" = EXCLUDED."IpAddress", "CurrentJobs" = 0,
                "LastHeartbeat" = EXCLUDED."LastHeartbeat",
                "RegisteredAt" = CASE WHEN i."ExpiresAt" > clock_timestamp() THEN i."RegisteredAt" ELSE EXCLUDED."RegisteredAt" END,
                "ExpiresAt" = EXCLUDED."ExpiresAt"
            """, cancellationToken, ("worker", registration.WorkerId), ("instance", registration.InstanceId), ("host", registration.HostName ?? string.Empty),
            ("ip", registration.IpAddress ?? string.Empty), ("instanceTtl", _instanceTtl));

        _logger.Debug("Worker registered: {WorkerId}:{InstanceId}", registration.WorkerId, registration.InstanceId);

        return true;
    }, default);

    /// <inheritdoc/>
    public Task<bool> UpdateHeartbeatAsync(string workerId, string instanceId, int currentJobs, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(async () =>
    {
        var updated = await dataSource.ExecuteAsync("""
            UPDATE "CoordinationWorkerInstances" SET "LastHeartbeat" = clock_timestamp(), "CurrentJobs" = @jobs, "ExpiresAt" = clock_timestamp() + @ttl
            WHERE "WorkerId" = @worker AND "InstanceId" = @instance AND "ExpiresAt" > clock_timestamp()
            """, cancellationToken, ("worker", workerId), ("instance", instanceId), ("jobs", currentJobs), ("ttl", _instanceTtl));

        if (updated == 0)
        {
            _logger.Warning("Heartbeat of {WorkerId}:{InstanceId} ignored: the instance is not registered or has expired.", workerId, instanceId);

            return false;
        }

        await KeepMetadataAsync([workerId], cancellationToken);

        return true;
    }, default);

    /// <inheritdoc/>
    public Task<int> BulkUpdateHeartbeatsAsync(List<(string WorkerId, string InstanceId, int CurrentJobs, long MemoryBytes, double CpuUsagePercent, DateTime Timestamp)> updates, CancellationToken cancellationToken = default) => outage.RunAsync<int>(async () =>
    {
        if (updates is not { Count: > 0 })
            return 0;

        try
        {
            // The latest heartbeat of an instance wins; a statement may touch a row only once.
            var latest = updates.GroupBy(u => (u.WorkerId, u.InstanceId)).Select(g => g.Last()).ToList();

            await dataSource.ExecuteAsync("""
                INSERT INTO "CoordinationWorkerInstances" AS i ("WorkerId", "InstanceId", "CurrentJobs", "MemoryBytes", "CpuUsagePercent", "LastHeartbeat", "RegisteredAt", "ExpiresAt")
                SELECT w, n, j, m, c, t, t, clock_timestamp() + @ttl
                FROM unnest(@workers, @instances, @jobs, @memory, @cpu, @times) AS u(w, n, j, m, c, t) ORDER BY w, n
                ON CONFLICT ("WorkerId", "InstanceId") DO UPDATE SET
                    "CurrentJobs" = EXCLUDED."CurrentJobs", "MemoryBytes" = EXCLUDED."MemoryBytes", "CpuUsagePercent" = EXCLUDED."CpuUsagePercent",
                    "LastHeartbeat" = EXCLUDED."LastHeartbeat",
                    "RegisteredAt" = CASE WHEN i."ExpiresAt" > clock_timestamp() THEN i."RegisteredAt" ELSE EXCLUDED."RegisteredAt" END,
                    "ExpiresAt" = EXCLUDED."ExpiresAt"
                """, cancellationToken,
                ("workers", latest.Select(u => u.WorkerId).ToArray()),
                ("instances", latest.Select(u => u.InstanceId).ToArray()),
                ("jobs", latest.Select(u => u.CurrentJobs).ToArray()),
                ("memory", latest.Select(u => u.MemoryBytes).ToArray()),
                ("cpu", latest.Select(u => u.CpuUsagePercent).ToArray()),
                ("times", latest.Select(u => ToUtc(u.Timestamp)).ToArray()),
                ("ttl", _instanceTtl));

            await KeepMetadataAsync([.. latest.Select(u => u.WorkerId).Distinct()], cancellationToken);

            return updates.Count;
        }
        catch (Exception ex) when (ex is not OperationCanceledException && !CoordinationOutage.IsOutage(ex))
        {
            _logger.Error(ex, "Failed to bulk update heartbeats");

            return 0;
        }
    }, default);

    /// <inheritdoc/>
    public Task<CachedWorker> GetWorkerAsync(string workerId, CancellationToken cancellationToken = default) => outage.RunAsync<CachedWorker>(async () =>
        await Projects.WorkerVisibility.CanSeeAsync(workerId, projectContext, workerProjects, cancellationToken) ? (await LoadWorkersAsync(workerId, cancellationToken)).FirstOrDefault() : null, default);

    /// <inheritdoc/>
    public Task<List<CachedWorker>> GetAllWorkersAsync(CancellationToken cancellationToken = default) => outage.RunAsync<List<CachedWorker>>(async () =>
        await Projects.WorkerVisibility.FilterAsync(await LoadWorkersAsync(null, cancellationToken), projectContext, workerProjects, cancellationToken), []);

    /// <inheritdoc/>
    public async Task<bool> IsWorkerActiveAsync(string workerId, CancellationToken cancellationToken = default)
        => (await GetWorkerAsync(workerId, cancellationToken))?.Status == WorkerStatus.Active;

    /// <inheritdoc/>
    public async Task<(int CurrentJobs, int? MaxParallelJobs)> GetWorkerCapacityAsync(string workerId, CancellationToken cancellationToken = default)
    {
        var worker = await GetWorkerAsync(workerId, cancellationToken);

        return worker == null ? (0, null) : (worker.CurrentJobs, worker.MaxParallelJobs);
    }

    /// <inheritdoc/>
    public Task<(int CurrentJobs, int? MaxParallelJobs)> GetConsumerCapacityAsync(string workerId, string jobType, CancellationToken cancellationToken = default) => outage.RunAsync<(int CurrentJobs, int? MaxParallelJobs)>(async () =>
    {
        var data = await dataSource.ScalarAsync<string>("""SELECT "Data" FROM "CoordinationWorkers" WHERE "WorkerId" = @worker AND "ExpiresAt" > clock_timestamp()""", cancellationToken, ("worker", workerId));
        int? max = null;

        if (data != null)
            max = ParseMetadata(JsonSerializer.Deserialize<WorkerDiscoveryRequest>(data).Metadata)?.JobConfigs?.FirstOrDefault(c => c.JobType == jobType)?.MaxParallelJobs;

        // An instance's count is capped by the job count of its heartbeat: without the cap, a job lost to the zombie detector
        // would hold capacity until its counter expires.
        var current = await dataSource.ScalarAsync<long>("""
            SELECT COALESCE(SUM(CASE WHEN c."InstanceId" = '' THEN c."Count" ELSE LEAST(c."Count", COALESCE(i."CurrentJobs", 0)) END), 0)
            FROM "CoordinationJobCounts" c
            LEFT JOIN "CoordinationWorkerInstances" i ON i."WorkerId" = c."WorkerId" AND i."InstanceId" = c."InstanceId" AND i."ExpiresAt" > clock_timestamp()
            WHERE c."WorkerId" = @worker AND c."JobType" = @type AND c."ExpiresAt" > clock_timestamp()
            """, cancellationToken, ("worker", workerId), ("type", jobType));

        return ((int)current, max);
    }, default);

    /// <inheritdoc/>
    public Task IncrementConsumerJobCountAsync(string workerId, string jobType, CancellationToken cancellationToken = default) => outage.RunAsync(() =>
        AddCountAsync(workerId, _workerLevel, jobType, 1, _workerJobCountTtl, cancellationToken));

    /// <inheritdoc/>
    public Task DecrementConsumerJobCountAsync(string workerId, string jobType, CancellationToken cancellationToken = default) => outage.RunAsync(() =>
        AddCountAsync(workerId, _workerLevel, jobType, -1, _workerJobCountTtl, cancellationToken));

    /// <inheritdoc/>
    public Task BatchUpdateConsumerJobCountsAsync(Dictionary<string, int> updates, CancellationToken cancellationToken = default) => outage.RunAsync(async () =>
    {
        if (updates is not { Count: > 0 })
            return;

        foreach (var (key, delta) in updates)
        {
            // "workerId:instanceId:jobType"
            var parts = key.Split(':');

            if (parts.Length == 3 && delta != 0)
                await AddCountAsync(parts[0], parts[1], parts[2], delta, _instanceJobCountTtl, cancellationToken);
        }
    });

    /// <inheritdoc/>
    public Task<List<string>> DetectZombieWorkersAsync(TimeSpan threshold, CancellationToken cancellationToken = default)
        => Task.FromResult(new List<string>()); // Expiry handles it.

    /// <inheritdoc/>
    public Task<bool> RemoveWorkerAsync(string workerId, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(async () =>
    {
        if (!await Projects.WorkerVisibility.CanRemoveAsync(workerId, projectContext, workerProjects, cancellationToken))
            return false;

        await dataSource.ExecuteAsync("""
            WITH instances AS (DELETE FROM "CoordinationWorkerInstances" WHERE "WorkerId" = @worker)
            DELETE FROM "CoordinationWorkers" WHERE "WorkerId" = @worker
            """, cancellationToken, ("worker", workerId));

        _logger.Information("Worker {WorkerId} removed", workerId);

        return true;
    }, default);

    /// <inheritdoc/>
    public Task<bool> RemoveWorkerInstanceAsync(string workerId, string instanceId, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(async () =>
    {
        await dataSource.ExecuteAsync("""
            WITH counts AS (DELETE FROM "CoordinationJobCounts" WHERE "WorkerId" = @worker AND "InstanceId" = @instance)
            DELETE FROM "CoordinationWorkerInstances" WHERE "WorkerId" = @worker AND "InstanceId" = @instance
            """, cancellationToken, ("worker", workerId), ("instance", instanceId));

        _logger.Information("Worker instance {InstanceId} removed", instanceId);

        return true;
    }, default);

    private Task AddCountAsync(string workerId, string instanceId, string jobType, int delta, TimeSpan ttl, CancellationToken cancellationToken)
        => dataSource.ExecuteAsync(_addCountSql, cancellationToken, ("worker", workerId), ("instance", instanceId), ("type", jobType), ("delta", delta), ("ttl", ttl));

    private Task KeepMetadataAsync(string[] workerIds, CancellationToken cancellationToken)
        => dataSource.ExecuteAsync("""
            UPDATE "CoordinationWorkers" SET "ExpiresAt" = clock_timestamp() + @ttl
            WHERE "WorkerId" IN (SELECT "WorkerId" FROM "CoordinationWorkers" WHERE "WorkerId" = ANY(@workers) AND "ExpiresAt" > clock_timestamp() ORDER BY "WorkerId" FOR UPDATE)
            """, cancellationToken, ("workers", workerIds), ("ttl", _metadataTtl));

    private async Task<List<CachedWorker>> LoadWorkersAsync(string workerId, CancellationToken cancellationToken)
    {
        var filter = workerId == null ? string.Empty : "AND w.\"WorkerId\" = @worker";
        (string Name, object Value)[] parameters = workerId == null ? [] : [("worker", workerId)];

        // The join drops workers without a live instance: they are offline, and their metadata waits for the next heartbeat.
        var rows = await dataSource.QueryAsync($"""
            SELECT w."WorkerId", w."Data", w."RegisteredAt", i."InstanceId", i."HostName", i."IpAddress", i."CurrentJobs", i."MemoryBytes",
                   i."CpuUsagePercent", i."LastHeartbeat", i."RegisteredAt"
            FROM "CoordinationWorkers" w
            JOIN "CoordinationWorkerInstances" i ON i."WorkerId" = w."WorkerId" AND i."ExpiresAt" > clock_timestamp()
            WHERE w."ExpiresAt" > clock_timestamp() {filter}
            ORDER BY w."WorkerId", i."InstanceId"
            """, r => (WorkerId: r.GetString(0), Data: r.GetString(1), RegisteredAt: r.GetDateTime(2), Instance: new WorkerInstance
            {
                InstanceId = r.GetString(3),
                HostName = r.IsDBNull(4) ? null : r.GetString(4),
                IpAddress = r.IsDBNull(5) ? null : r.GetString(5),
                CurrentJobs = r.GetInt32(6),
                MemoryBytes = r.GetInt64(7),
                CpuUsagePercent = r.GetDouble(8),
                Status = WorkerStatus.Active,
                LastHeartbeat = r.GetDateTime(9),
                RegisteredAt = r.GetDateTime(10)
            }), cancellationToken, parameters);

        return [.. rows.GroupBy(r => r.WorkerId).Select(group =>
        {
            var data = JsonSerializer.Deserialize<WorkerDiscoveryRequest>(group.First().Data);
            var instances = group.Select(r => r.Instance).ToList();

            return new CachedWorker
            {
                WorkerId = group.Key,
                DisplayName = data.DisplayName ?? string.Empty,
                RoutingPatterns = data.RoutingPatterns ?? [],
                JobDataDefinitions = data.JobDataDefinitions ?? [],
                JobResultDefinitions = data.JobResultDefinitions ?? [],
                JobNames = data.JobTypes ?? [],
                MaxParallelJobs = data.MaxParallelJobs,
                Version = data.Version ?? string.Empty,
                Metadata = ParseMetadata(data.Metadata) ?? new WorkerMetadata(),
                RegisteredAt = group.First().RegisteredAt,
                Status = WorkerStatus.Active,
                LastHeartbeat = instances.Max(i => i.LastHeartbeat),
                CurrentJobs = instances.Sum(i => i.CurrentJobs),
                MemoryBytes = instances.Sum(i => i.MemoryBytes),
                CpuUsagePercent = Math.Round(instances.Average(i => i.CpuUsagePercent), 2),
                Instances = instances
            };
        })];
    }

    private static WorkerMetadata ParseMetadata(string metadata)
    {
        try
        {
            return string.IsNullOrEmpty(metadata) ? null : JsonSerializer.Deserialize<WorkerMetadata>(metadata);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static DateTime ToUtc(DateTime value) => value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime();
}
