using Milvaion.Application.Execution;
using Milvaion.Domain.Enums;
using Milvaion.Infrastructure.Services.Postgres;
using Npgsql;

namespace Milvaion.Infrastructure.Services.Execution;

/// <summary>
/// Rate limit counters in PostgreSQL, for Milvaion without Redis. One row per counter keeps the units of its current window;
/// a run spends from all of its counters in one transaction, which is rolled back when one of them has no room.
/// </summary>
public sealed class PostgresRateLimitCounters(NpgsqlDataSource dataSource) : IRateLimitCounters
{
    // Rows of windows that ended long ago are removed now and then, not on every call.
    private static long _nextCleanupTicks;

    private const string TakeSql = """
        INSERT INTO "RateLimitCounters" AS c ("Counter", "ProjectId", "Name", "Key", "WindowStart", "Used")
        VALUES (@counter, @project, @name, @key, @start, @units)
        ON CONFLICT ("Counter") DO UPDATE
           SET "Used" = CASE WHEN c."WindowStart" = EXCLUDED."WindowStart" THEN c."Used" + EXCLUDED."Used" ELSE EXCLUDED."Used" END,
               "WindowStart" = EXCLUDED."WindowStart"
        RETURNING "Used"
        """;

    /// <inheritdoc/>
    public async Task<RateLimitTakeResult> TryTakeAsync(IReadOnlyList<RateLimitTake> takes, DateTime now, CancellationToken cancellationToken)
    {
        if (takes.Count == 0)
            return RateLimitTakeResult.Ok;

        await CleanupAsync(now, cancellationToken);

        await using var connection = await dataSource.OpenAsync(cancellationToken);
        await using var tx = await connection.BeginTransactionAsync(cancellationToken);

        // The takes come in the order of their counters, so two runs lock shared rows in one order.
        foreach (var take in takes)
        {
            await using var command = connection.Command(TakeSql,
                                                         ("counter", take.Counter),
                                                         ("project", take.ProjectId),
                                                         ("name", take.Name),
                                                         ("key", (object)(take.Key == null ? null : RateLimitRules.KeyValue(take.Key)) ?? DBNull.Value),
                                                         ("start", RateLimitRules.WindowStart(take.Window, now)),
                                                         ("units", take.Units));
            command.Transaction = tx;

            var used = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken));

            if (used > take.Limit)
            {
                await tx.RollbackAsync(cancellationToken);

                return new RateLimitTakeResult(false, take, used - take.Units, RateLimitRules.WindowEnd(take.Window, now));
            }
        }

        await tx.CommitAsync(cancellationToken);

        return RateLimitTakeResult.Ok;
    }

    /// <inheritdoc/>
    public async Task<List<RateLimitUsage>> GetUsageAsync(int projectId, IReadOnlyList<(string Name, RateLimitWindow Window, bool PerKey)> limits, DateTime now, int topKeys, CancellationToken cancellationToken)
    {
        var usage = new List<RateLimitUsage>();

        foreach (var (name, window, perKey) in limits)
        {
            var rows = await dataSource.QueryAsync("""
                SELECT "Key", "Used" FROM "RateLimitCounters"
                WHERE "ProjectId" = @project AND "Name" = @name AND "WindowStart" = @start
                ORDER BY "Used" DESC, "Key"
                """, r => new RateLimitKeyUsage(r.IsDBNull(0) ? null : r.GetString(0), r.GetInt32(1)), cancellationToken,
                ("project", projectId), ("name", name), ("start", RateLimitRules.WindowStart(window, now)));

            var keyed = rows.Where(r => perKey ? r.Key != null : r.Key == null).ToList();

            usage.Add(new RateLimitUsage(name, keyed.Sum(r => r.Used), perKey ? [.. keyed.Take(topKeys)] : null, RateLimitRules.WindowEnd(window, now)));
        }

        return usage;
    }

    private async Task CleanupAsync(DateTime now, CancellationToken cancellationToken)
    {
        var next = Interlocked.Read(ref _nextCleanupTicks);

        if (now.Ticks < next || Interlocked.CompareExchange(ref _nextCleanupTicks, now.AddMinutes(10).Ticks, next) != next)
            return;

        // A day window is the longest; anything older than two days is spent history.
        await dataSource.ExecuteAsync("""DELETE FROM "RateLimitCounters" WHERE "WindowStart" < @before""", cancellationToken, ("before", now.AddDays(-2)));
    }
}
