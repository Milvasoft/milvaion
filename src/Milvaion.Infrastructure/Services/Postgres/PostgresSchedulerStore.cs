using Microsoft.Extensions.Logging;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Utils.Scheduling;
using Milvaion.Infrastructure.Services.Coordination;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;
using Npgsql;
using System.Globalization;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// PostgreSQL schedule, job cache and running-job set. Execution times are kept in whole seconds, as on Redis.
/// </summary>
public class PostgresSchedulerStore(NpgsqlDataSource dataSource, PostgresOutageGuard outage, ILoggerFactory loggerFactory) : ISchedulerStore
{
    private static readonly TimeSpan _defaultCacheTtl = TimeSpan.FromHours(24);

    private const string _lastPollKey = "dispatcher:last_poll";
    private const string _lastOutageKey = "dispatcher:last_outage";

    private readonly PostgresKeyValueStore _entries = new(dataSource);
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<PostgresSchedulerStore>();

    #region Schedule

    /// <inheritdoc/>
    public Task<bool> AddToScheduledSetAsync(Guid jobId, DateTime executeAt, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(() =>
        ScheduleAsync(jobId, executeAt, cancellationToken), default);

    /// <inheritdoc/>
    public Task<List<Guid>> GetDueJobsAsync(DateTime now, int limit = 100, CancellationToken cancellationToken = default) => outage.RunAsync<List<Guid>>(() =>
        dataSource.QueryAsync("""
            SELECT "JobId" FROM "CoordinationSchedule" WHERE "ExecuteAt" <= @now ORDER BY "ExecuteAt", "JobId" LIMIT @limit
            """, r => r.GetGuid(0), cancellationToken, ("now", ToSeconds(now)), ("limit", limit)), []);

    /// <inheritdoc/>
    public Task<List<KeyValuePair<Guid, DateTime>>> GetScheduledJobsInRangeAsync(DateTime from, DateTime? to = null, int limit = 100, CancellationToken cancellationToken = default) => outage.RunAsync<List<KeyValuePair<Guid, DateTime>>>(() =>
        dataSource.QueryAsync("""
            SELECT "JobId", "ExecuteAt" FROM "CoordinationSchedule"
            WHERE "ExecuteAt" >= @from AND "ExecuteAt" <= @to ORDER BY "ExecuteAt", "JobId" LIMIT @limit
            """, r => KeyValuePair.Create(r.GetGuid(0), FromSeconds(r.GetInt64(1))), cancellationToken,
            ("from", ToSeconds(from)), ("to", to.HasValue ? ToSeconds(to.Value) : long.MaxValue), ("limit", limit)), []);

    /// <inheritdoc/>
    public async Task<bool> RemoveFromScheduledSetAsync(Guid jobId, CancellationToken cancellationToken = default)
        => await RemoveFromScheduledSetBulkAsync([jobId], cancellationToken) == 1;

    /// <inheritdoc/>
    public Task<long> RemoveFromScheduledSetBulkAsync(IEnumerable<Guid> jobIds, CancellationToken cancellationToken = default) => outage.RunAsync<long>(() =>
        DeleteJobsAsync("CoordinationSchedule", jobIds, cancellationToken), default);

    /// <inheritdoc/>
    public Task<bool> UpdateScheduleAsync(Guid jobId, DateTime newExecuteAt, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(async () =>
    {
        await ScheduleAsync(jobId, newExecuteAt, cancellationToken);

        return true;
    }, default);

    /// <inheritdoc/>
    public async Task<DateTime?> GetScheduledTimeAsync(Guid jobId, CancellationToken cancellationToken = default)
        => (await GetScheduledTimesBulkAsync([jobId], cancellationToken)).GetValueOrDefault(jobId);

    /// <inheritdoc/>
    public Task<Dictionary<Guid, DateTime?>> GetScheduledTimesBulkAsync(IEnumerable<Guid> jobIds, CancellationToken cancellationToken = default) => outage.RunAsync<Dictionary<Guid, DateTime?>>(async () =>
    {
        var result = jobIds.Distinct().ToDictionary(id => id, _ => (DateTime?)null);

        if (result.Count == 0)
            return result;

        var rows = await dataSource.QueryAsync("""SELECT "JobId", "ExecuteAt" FROM "CoordinationSchedule" WHERE "JobId" = ANY(@ids)""",
                                               r => (Id: r.GetGuid(0), At: FromSeconds(r.GetInt64(1))), cancellationToken, ("ids", result.Keys.ToArray()));

        foreach (var (id, at) in rows)
            result[id] = at;

        return result;
    }, []);

    /// <inheritdoc/>
    public Task<long> GetScheduledJobsCountAsync(CancellationToken cancellationToken = default) => outage.RunAsync<long>(() =>
        dataSource.ScalarAsync<long>("""SELECT COUNT(*) FROM "CoordinationSchedule" """, cancellationToken), default);

    /// <inheritdoc/>
    public Task<DispatcherOutage> RecordDispatcherPollAsync(DateTime nowUtc, TimeSpan gapThreshold, CancellationToken cancellationToken = default) => outage.RunAsync<DispatcherOutage>(() =>
    {
        var nowMs = new DateTimeOffset(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

        // Serialized, so two instances polling at once cannot both see the old value and record overlapping outages.
        return dataSource.InLockedTransactionAsync(_lastPollKey, async connection =>
        {
            async Task<string> ReadAsync(string key)
            {
                await using var command = connection.Command("""SELECT "Value" FROM "CoordinationEntries" WHERE "Key" = @key""", ("key", key));

                return await command.ExecuteScalarAsync(cancellationToken) as string;
            }

            async Task WriteAsync(string key, string value)
            {
                await using var command = connection.Command("""
                    INSERT INTO "CoordinationEntries" ("Key", "Value") VALUES (@key, @value)
                    ON CONFLICT ("Key") DO UPDATE SET "Value" = EXCLUDED."Value"
                    """, ("key", key), ("value", value));

                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            var previous = await ReadAsync(_lastPollKey);

            await WriteAsync(_lastPollKey, nowMs.ToString(CultureInfo.InvariantCulture));

            if (long.TryParse(previous, NumberStyles.Integer, CultureInfo.InvariantCulture, out var previousMs) && nowMs - previousMs > (long)gapThreshold.TotalMilliseconds)
                await WriteAsync(_lastOutageKey, $"{previousMs}|{nowMs}");

            var parts = (await ReadAsync(_lastOutageKey))?.Split('|');

            if (parts is not { Length: 2 } || !long.TryParse(parts[0], out var startMs) || !long.TryParse(parts[1], out var endMs))
                return null;

            return new DispatcherOutage(DateTimeOffset.FromUnixTimeMilliseconds(startMs).UtcDateTime, DateTimeOffset.FromUnixTimeMilliseconds(endMs).UtcDateTime);
        }, cancellationToken);
    }, default);

    /// <inheritdoc/>
    public Task<bool> SeedDispatcherOutageAsync(DispatcherOutage seed, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(() =>
    {
        var startMs = new DateTimeOffset(DateTime.SpecifyKind(seed.StartUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();
        var endMs = new DateTimeOffset(DateTime.SpecifyKind(seed.EndUtc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

        return dataSource.InLockedTransactionAsync(_lastPollKey, async connection =>
        {
            await using (var read = connection.Command("""SELECT COUNT(*) FROM "CoordinationEntries" WHERE "Key" = @key""", ("key", _lastPollKey)))
            {
                if (Convert.ToInt64(await read.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture) > 0)
                    return false;
            }

            foreach (var (key, value) in new[] { (_lastPollKey, endMs.ToString(CultureInfo.InvariantCulture)), (_lastOutageKey, $"{startMs}|{endMs}") })
            {
                await using var write = connection.Command("""
                    INSERT INTO "CoordinationEntries" ("Key", "Value") VALUES (@key, @value)
                    ON CONFLICT ("Key") DO UPDATE SET "Value" = EXCLUDED."Value"
                    """, ("key", key), ("value", value));

                await write.ExecuteNonQueryAsync(cancellationToken);
            }

            return true;
        }, cancellationToken);
    }, false);

    #endregion

    #region Job cache

    /// <inheritdoc/>
    public Task<bool> CacheJobDetailsAsync(ScheduledJob job, TimeSpan? ttl = null, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(async () =>
    {
        var expiry = ttl ?? _defaultCacheTtl;

        await _entries.SetAsync(JobKey(job.Id), JsonSerializer.Serialize(CachedJobFields.ToFields(job)), expiry, cancellationToken);

        if (job.IsExternal && !string.IsNullOrEmpty(job.ExternalJobId))
            await _entries.SetAsync(ExternalKey(job.ExternalJobId), job.Id.ToString(), expiry, cancellationToken);

        return true;
    }, default);

    /// <inheritdoc/>
    public async Task<ScheduledJob> GetCachedJobAsync(Guid jobId, CancellationToken cancellationToken = default)
        => (await GetCachedJobsBulkAsync([jobId], cancellationToken)).GetValueOrDefault(jobId);

    /// <inheritdoc/>
    public Task<Dictionary<Guid, ScheduledJob>> GetCachedJobsBulkAsync(IEnumerable<Guid> jobIds, CancellationToken cancellationToken = default) => outage.RunAsync<Dictionary<Guid, ScheduledJob>>(async () =>
    {
        var values = await GetValuesAsync(jobIds.Distinct().Select(JobKey), cancellationToken);
        var result = new Dictionary<Guid, ScheduledJob>(values.Count);

        foreach (var value in values.Values)
        {
            try
            {
                var job = CachedJobFields.FromFields(JsonSerializer.Deserialize<Dictionary<string, string>>(value));

                result[job.Id] = job;
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Failed to deserialize a cached job");
            }
        }

        return result;
    }, []);

    /// <inheritdoc/>
    public Task<bool> RemoveCachedJobAsync(Guid jobId, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(() =>
        _entries.DeleteAsync(JobKey(jobId), cancellationToken), default);

    /// <inheritdoc/>
    public Task<long> RemoveCachedJobsBulkAsync(IEnumerable<Guid> jobIds, CancellationToken cancellationToken = default) => outage.RunAsync<long>(async () =>
    {
        var keys = jobIds.Select(JobKey).ToArray();

        if (keys.Length == 0)
            return 0;

        return await dataSource.ScalarAsync<long>($"""
            WITH deleted AS (
                DELETE FROM "CoordinationEntries" WHERE "Key" IN (SELECT "Key" FROM "CoordinationEntries" WHERE "Key" = ANY(@keys) ORDER BY "Key" FOR UPDATE)
                RETURNING "ExpiresAt")
            SELECT COUNT(*) FROM deleted WHERE {PostgresKeyValueStore.NotExpired}
            """, cancellationToken, ("keys", keys));
    }, default);

    /// <inheritdoc/>
    public Task<bool> UpdateCachedJobFieldsAsync(Guid jobId, Dictionary<string, object> fieldsToUpdate, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(async () =>
    {
        var fields = fieldsToUpdate.ToDictionary(f => f.Key, f => f.Value?.ToString() ?? string.Empty);

        return await dataSource.ExecuteAsync($"""
            UPDATE "CoordinationEntries" SET "Value" = ("Value"::jsonb || @fields::jsonb)::text
            WHERE "Key" = @key AND {PostgresKeyValueStore.NotExpired}
            """, cancellationToken, ("key", JobKey(jobId)), ("fields", JsonSerializer.Serialize(fields))) == 1;
    }, default);

    /// <inheritdoc/>
    public Task<Guid?> GetJobIdByExternalIdAsync(string externalJobId, CancellationToken cancellationToken = default) => outage.RunAsync<Guid?>(async () =>
    {
        if (string.IsNullOrEmpty(externalJobId))
            return null;

        return Guid.TryParse(await _entries.GetAsync(ExternalKey(externalJobId), cancellationToken), out var jobId) ? jobId : null;
    }, default);

    /// <inheritdoc/>
    public Task<Dictionary<string, Guid>> GetJobIdsByExternalIdsBulkAsync(IEnumerable<string> externalJobIds, CancellationToken cancellationToken = default) => outage.RunAsync<Dictionary<string, Guid>>(async () =>
    {
        var ids = externalJobIds.Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
        var values = await GetValuesAsync(ids.Select(ExternalKey), cancellationToken);
        var result = new Dictionary<string, Guid>();

        foreach (var id in ids)
        {
            if (values.TryGetValue(ExternalKey(id), out var value) && Guid.TryParse(value, out var jobId))
                result[id] = jobId;
        }

        return result;
    }, []);

    /// <inheritdoc/>
    public Task SetExternalJobIdMappingAsync(string externalJobId, Guid jobId, CancellationToken cancellationToken = default) => outage.RunAsync(async () =>
    {
        if (!string.IsNullOrEmpty(externalJobId))
            await _entries.SetAsync(ExternalKey(externalJobId), jobId.ToString(), cancellationToken: cancellationToken);
    });

    /// <inheritdoc/>
    public Task SetExternalJobIdMappingsBulkAsync(Dictionary<string, Guid> mappings, CancellationToken cancellationToken = default) => outage.RunAsync(async () =>
    {
        var valid = mappings?.Where(m => !string.IsNullOrEmpty(m.Key)).ToList();

        if (valid is not { Count: > 0 })
            return;

        await dataSource.ExecuteAsync("""
            INSERT INTO "CoordinationEntries" ("Key", "Value")
            SELECT k, v FROM unnest(@keys, @values) AS m(k, v) ORDER BY k
            ON CONFLICT ("Key") DO UPDATE SET "Value" = EXCLUDED."Value", "ExpiresAt" = NULL
            """, cancellationToken, ("keys", valid.Select(m => ExternalKey(m.Key)).ToArray()), ("values", valid.Select(m => m.Value.ToString()).ToArray()));
    });

    #endregion

    #region Running jobs

    /// <inheritdoc/>
    public Task<bool> TryMarkJobAsRunningAsync(Guid jobId, Guid correlationId, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(async () =>
        await dataSource.ExecuteAsync("""INSERT INTO "CoordinationRunningJobs" ("JobId") VALUES (@id) ON CONFLICT DO NOTHING""", cancellationToken, ("id", jobId)) == 1, default);

    /// <inheritdoc/>
    public Task MarkJobAsRunningAsync(Guid jobId, Guid correlationId, CancellationToken cancellationToken = default)
        => TryMarkJobAsRunningAsync(jobId, correlationId, cancellationToken);

    /// <inheritdoc/>
    public Task<bool> MarkJobAsCompletedAsync(Guid jobId, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(async () =>
    {
        await DeleteJobsAsync("CoordinationRunningJobs", [jobId], cancellationToken);

        return true;
    }, default);

    /// <inheritdoc/>
    public async Task<bool> IsJobRunningAsync(Guid jobId, CancellationToken cancellationToken = default)
        => (await GetRunningJobIdsAsync([jobId], cancellationToken)).Count > 0;

    /// <inheritdoc/>
    public Task<HashSet<Guid>> GetRunningJobIdsAsync(IEnumerable<Guid> jobIds, CancellationToken cancellationToken = default) => outage.RunAsync<HashSet<Guid>>(async () =>
    {
        var ids = jobIds.ToArray();

        if (ids.Length == 0)
            return [];

        return [.. await dataSource.QueryAsync("""SELECT "JobId" FROM "CoordinationRunningJobs" WHERE "JobId" = ANY(@ids)""", r => r.GetGuid(0), cancellationToken, ("ids", ids))];
    }, []);

    /// <inheritdoc/>
    public Task<HashSet<Guid>> GetAllRunningJobIdsAsync(CancellationToken cancellationToken = default) => outage.RunAsync<HashSet<Guid>>(async () =>
        [.. await dataSource.QueryAsync("""SELECT "JobId" FROM "CoordinationRunningJobs" """, r => r.GetGuid(0), cancellationToken)], []);

    /// <inheritdoc/>
    public Task<long> RemoveRunningJobsAsync(IEnumerable<Guid> jobIds, CancellationToken cancellationToken = default) => outage.RunAsync<long>(() =>
        DeleteJobsAsync("CoordinationRunningJobs", jobIds, cancellationToken), default);

    /// <inheritdoc/>
    public Task<long> RemoveAllRunningJobsForWorkerAsync(string workerId, CancellationToken cancellationToken = default) => outage.RunAsync<long>(async () =>
    {
        if (string.IsNullOrWhiteSpace(workerId))
            return 0;

        // As on Redis, the worker of a running job is read from its cached details.
        return await dataSource.ExecuteAsync("""
            DELETE FROM "CoordinationRunningJobs" r USING "CoordinationEntries" e
            WHERE e."Key" = 'job:' || r."JobId"::text AND e."Value"::jsonb ->> 'WorkerId' = @worker
            """, cancellationToken, ("worker", workerId));
    }, default);

    #endregion

    private Task<bool> ScheduleAsync(Guid jobId, DateTime executeAt, CancellationToken cancellationToken)
        => dataSource.ScalarAsync<bool>("""
            INSERT INTO "CoordinationSchedule" ("JobId", "ExecuteAt") VALUES (@id, @at)
            ON CONFLICT ("JobId") DO UPDATE SET "ExecuteAt" = EXCLUDED."ExecuteAt"
            RETURNING (xmax = 0)
            """, cancellationToken, ("id", jobId), ("at", ToSeconds(executeAt)));

    private async Task<long> DeleteJobsAsync(string table, IEnumerable<Guid> jobIds, CancellationToken cancellationToken)
    {
        var ids = jobIds.ToArray();

        if (ids.Length == 0)
            return 0;

        // Locked in id order, so concurrent bulk deletes cannot deadlock.
        return await dataSource.ExecuteAsync($"""
            DELETE FROM "{table}" WHERE "JobId" IN (SELECT "JobId" FROM "{table}" WHERE "JobId" = ANY(@ids) ORDER BY "JobId" FOR UPDATE)
            """, cancellationToken, ("ids", ids));
    }

    private async Task<Dictionary<string, string>> GetValuesAsync(IEnumerable<string> keys, CancellationToken cancellationToken)
    {
        var keyArray = keys.ToArray();

        if (keyArray.Length == 0)
            return [];

        var rows = await dataSource.QueryAsync($"""SELECT "Key", "Value" FROM "CoordinationEntries" WHERE "Key" = ANY(@keys) AND {PostgresKeyValueStore.NotExpired}""",
                                               r => (Key: r.GetString(0), Value: r.GetString(1)), cancellationToken, ("keys", keyArray));

        return rows.ToDictionary(r => r.Key, r => r.Value);
    }

    private static string JobKey(Guid jobId) => $"job:{jobId}";

    private static string ExternalKey(string externalJobId) => $"external:{externalJobId}";

    private static long ToSeconds(DateTime dateTime) => new DateTimeOffset(dateTime.ToUniversalTime()).ToUnixTimeSeconds();

    private static DateTime FromSeconds(long seconds) => DateTimeOffset.FromUnixTimeSeconds(seconds).UtcDateTime;
}
