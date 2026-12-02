using Milvaion.Application.Interfaces.Coordination;
using Npgsql;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// PostgreSQL distributed locks: one row per lock with its owner and expiry, so a lock outlives neither its TTL nor needs a
/// connection of its own.
/// </summary>
public class PostgresLockService(NpgsqlDataSource dataSource, PostgresOutageGuard outage) : ILockService
{
    private readonly PostgresKeyValueStore _entries = new(dataSource);

    /// <inheritdoc/>
    public Task<bool> TryAcquireLockAsync(Guid jobId, string workerId, TimeSpan ttl, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(() =>
        _entries.TrySetAsync(JobKey(jobId), workerId, ttl, cancellationToken), default);

    /// <inheritdoc/>
    public Task<bool> ReleaseLockAsync(Guid jobId, string workerId, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(() =>
        _entries.DeleteIfEqualsAsync(JobKey(jobId), workerId, cancellationToken), default);

    /// <inheritdoc/>
    public async Task<bool> IsLockedAsync(Guid jobId, CancellationToken cancellationToken = default)
        => await GetLockOwnerAsync(jobId, cancellationToken) != null;

    /// <inheritdoc/>
    public Task<string> GetLockOwnerAsync(Guid jobId, CancellationToken cancellationToken = default) => outage.RunAsync<string>(() =>
        _entries.GetAsync(JobKey(jobId), cancellationToken), default);

    /// <inheritdoc/>
    public Task<bool> ExtendLockAsync(Guid jobId, string workerId, TimeSpan ttl, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(() =>
        ExtendAsync(JobKey(jobId), workerId, ttl, cancellationToken), default);

    /// <inheritdoc/>
    public Task<Dictionary<Guid, bool>> TryAcquireLocksBulkAsync(List<Guid> jobIds, string workerId, TimeSpan ttl, CancellationToken cancellationToken = default) => outage.RunAsync<Dictionary<Guid, bool>>(async () =>
    {
        var result = jobIds.Distinct().ToDictionary(id => id, _ => false);

        if (result.Count == 0)
            return result;

        // Rows are taken in key order, so two instances locking overlapping sets cannot deadlock.
        var acquired = await dataSource.QueryAsync("""
            INSERT INTO "CoordinationEntries" AS e ("Key", "Value", "ExpiresAt")
            SELECT k, @owner, clock_timestamp() + @ttl FROM unnest(@keys) AS k ORDER BY k
            ON CONFLICT ("Key") DO UPDATE SET "Value" = EXCLUDED."Value", "ExpiresAt" = EXCLUDED."ExpiresAt"
            WHERE e."ExpiresAt" <= clock_timestamp()
            RETURNING e."Key"
            """, r => r.GetString(0), cancellationToken, ("keys", result.Keys.Select(JobKey).ToArray()), ("owner", workerId), ("ttl", ttl));

        var keys = acquired.ToHashSet(StringComparer.Ordinal);

        foreach (var id in result.Keys.ToList())
            result[id] = keys.Contains(JobKey(id));

        return result;
    }, jobIds.Distinct().ToDictionary(id => id, _ => false));

    /// <inheritdoc/>
    public Task<int> ReleaseLocksBulkAsync(List<Guid> jobIds, string workerId, CancellationToken cancellationToken = default) => outage.RunAsync<int>(async () =>
    {
        if (jobIds.Count == 0)
            return 0;

        return await dataSource.ExecuteAsync($"""
            DELETE FROM "CoordinationEntries" WHERE "Key" IN (
                SELECT "Key" FROM "CoordinationEntries"
                WHERE "Key" = ANY(@keys) AND "Value" = @owner AND {PostgresKeyValueStore.NotExpired}
                ORDER BY "Key" FOR UPDATE)
            """, cancellationToken, ("keys", jobIds.Select(JobKey).ToArray()), ("owner", workerId));
    }, default);

    /// <inheritdoc/>
    public Task<bool> TryAcquireNamedLockAsync(string lockName, string workerId, TimeSpan ttl, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(() =>
        _entries.TrySetAsync(NamedKey(lockName), workerId, ttl, cancellationToken), default);

    /// <inheritdoc/>
    public Task<bool> ReleaseNamedLockAsync(string lockName, string workerId, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(() =>
        _entries.DeleteIfEqualsAsync(NamedKey(lockName), workerId, cancellationToken), default);

    /// <inheritdoc/>
    public Task<bool> ExtendNamedLockAsync(string lockName, string workerId, TimeSpan ttl, CancellationToken cancellationToken = default) => outage.RunAsync<bool>(() =>
        ExtendAsync(NamedKey(lockName), workerId, ttl, cancellationToken), default);

    private async Task<bool> ExtendAsync(string key, string owner, TimeSpan ttl, CancellationToken cancellationToken)
        => await dataSource.ExecuteAsync("""
            UPDATE "CoordinationEntries" SET "ExpiresAt" = clock_timestamp() + @ttl
            WHERE "Key" = @key AND "Value" = @owner AND "ExpiresAt" > clock_timestamp()
            """, cancellationToken, ("key", key), ("owner", owner), ("ttl", ttl)) == 1;

    private static string JobKey(Guid jobId) => $"lock:{jobId}";

    private static string NamedKey(string lockName) => $"global_lock:{lockName}";
}
