using Milvaion.Application.Interfaces.Coordination;
using Npgsql;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// PostgreSQL <see cref="IKeyValueStore"/>. Expiry uses the database clock; expired rows count as absent until they are purged.
/// </summary>
public class PostgresKeyValueStore(NpgsqlDataSource dataSource) : IKeyValueStore
{
    internal const string NotExpired = """("ExpiresAt" IS NULL OR "ExpiresAt" > clock_timestamp())""";

    /// <inheritdoc/>
    public Task<string> GetAsync(string key, CancellationToken cancellationToken = default)
        => dataSource.ScalarAsync<string>($"""SELECT "Value" FROM "CoordinationEntries" WHERE "Key" = @key AND {NotExpired}""", cancellationToken, ("key", key));

    /// <inheritdoc/>
    public Task SetAsync(string key, string value, TimeSpan? ttl = null, CancellationToken cancellationToken = default)
        => dataSource.ExecuteAsync("""
            INSERT INTO "CoordinationEntries" ("Key", "Value", "ExpiresAt") VALUES (@key, @value, clock_timestamp() + @ttl::interval)
            ON CONFLICT ("Key") DO UPDATE SET "Value" = EXCLUDED."Value", "ExpiresAt" = EXCLUDED."ExpiresAt"
            """, cancellationToken, ("key", key), ("value", value), ("ttl", ttl));

    /// <inheritdoc/>
    public async Task<bool> TrySetAsync(string key, string value, TimeSpan ttl, CancellationToken cancellationToken = default)
        => await dataSource.ExecuteAsync("""
            INSERT INTO "CoordinationEntries" AS e ("Key", "Value", "ExpiresAt") VALUES (@key, @value, clock_timestamp() + @ttl)
            ON CONFLICT ("Key") DO UPDATE SET "Value" = EXCLUDED."Value", "ExpiresAt" = EXCLUDED."ExpiresAt"
            WHERE e."ExpiresAt" <= clock_timestamp()
            """, cancellationToken, ("key", key), ("value", value), ("ttl", ttl)) == 1;

    /// <inheritdoc/>
    public async Task<bool> DeleteAsync(string key, CancellationToken cancellationToken = default)
        => await dataSource.ScalarAsync<bool>($"""
            WITH deleted AS (DELETE FROM "CoordinationEntries" WHERE "Key" = @key RETURNING "ExpiresAt")
            SELECT EXISTS (SELECT 1 FROM deleted WHERE {NotExpired})
            """, cancellationToken, ("key", key));

    /// <inheritdoc/>
    public async Task<bool> DeleteIfEqualsAsync(string key, string expectedValue, CancellationToken cancellationToken = default)
        => await dataSource.ExecuteAsync($"""
            DELETE FROM "CoordinationEntries" WHERE "Key" = @key AND "Value" = @value AND {NotExpired}
            """, cancellationToken, ("key", key), ("value", expectedValue)) == 1;
}
