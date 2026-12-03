using Microsoft.Extensions.Logging;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Infrastructure.Services.Coordination;
using Milvasoft.Core.Abstractions;
using Milvasoft.DataAccess.EfCore.Bulk;
using Milvasoft.Milvaion.Sdk.Utils;
using Npgsql;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// PostgreSQL dashboard counters. A counter never goes below zero.
/// </summary>
public class PostgresStatsStore(NpgsqlDataSource dataSource, PostgresOutageGuard outage, ILoggerFactory loggerFactory) : IStatsStore
{
    private const string _lockName = "stats";
    private const string _total = "Total";
    private const string _durationSum = "DurationSum";
    private const string _durationCount = "DurationCount";

    private static readonly string[] _names = [_total, "Queued", "Running", "Completed", "Failed", "Cancelled", "TimedOut", "Unknown", _durationSum, _durationCount];

    private const string _addSql = """
        INSERT INTO "CoordinationCounters" AS c ("Name", "Value") VALUES (@name, GREATEST(0, @delta))
        ON CONFLICT ("Name") DO UPDATE SET "Value" = GREATEST(0, c."Value" + @delta)
        """;

    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<PostgresStatsStore>();

    /// <inheritdoc/>
    public Task IncrementTotalOccurrencesAsync(CancellationToken cancellationToken = default) => IncrementTotalOccurrencesAsync(1, cancellationToken);

    /// <inheritdoc/>
    public Task IncrementTotalOccurrencesAsync(int count, CancellationToken cancellationToken = default) => outage.RunAsync(() =>
        count > 0 ? AddAsync(_total, count, cancellationToken) : Task.CompletedTask);

    /// <inheritdoc/>
    public Task DecrementTotalOccurrencesAsync(int count, CancellationToken cancellationToken = default) => outage.RunAsync(() =>
        count > 0 ? AddAsync(_total, -count, cancellationToken) : Task.CompletedTask);

    /// <inheritdoc/>
    public Task IncrementStatusCounterAsync(JobOccurrenceStatus status, CancellationToken cancellationToken = default)
        => IncrementStatusCounterAsync(status, 1, cancellationToken);

    /// <inheritdoc/>
    public Task IncrementStatusCounterAsync(JobOccurrenceStatus status, int count, CancellationToken cancellationToken = default) => outage.RunAsync(() =>
        count > 0 && NameOf(status) is { } name ? AddAsync(name, count, cancellationToken) : Task.CompletedTask);

    /// <inheritdoc/>
    public Task DecrementStatusCounterAsync(JobOccurrenceStatus status, CancellationToken cancellationToken = default)
        => DecrementStatusCounterAsync(status, 1, cancellationToken);

    /// <inheritdoc/>
    public Task DecrementStatusCounterAsync(JobOccurrenceStatus status, int count, CancellationToken cancellationToken = default) => outage.RunAsync(() =>
        count > 0 && NameOf(status) is { } name ? AddAsync(name, -count, cancellationToken) : Task.CompletedTask);

    /// <inheritdoc/>
    public Task UpdateStatusCountersAsync(JobOccurrenceStatus oldStatus, JobOccurrenceStatus newStatus, CancellationToken cancellationToken = default) => outage.RunAsync(() =>
        AddAllAsync([(NameOf(oldStatus), -1), (NameOf(newStatus), 1)], cancellationToken));

    /// <inheritdoc/>
    public Task<Dictionary<string, long>> GetStatisticsAsync(CancellationToken cancellationToken = default) => outage.RunAsync<Dictionary<string, long>>(async () =>
    {
        var result = _names.ToDictionary(name => name, _ => 0L);
        var rows = await dataSource.QueryAsync("""SELECT "Name", "Value" FROM "CoordinationCounters" """, r => (Name: r.GetString(0), Value: r.GetInt64(1)), cancellationToken);

        foreach (var (name, value) in rows.Where(r => result.ContainsKey(r.Name)))
            result[name] = value;

        return result;
    }, []);

    /// <inheritdoc/>
    public Task ResetCountersAsync(CancellationToken cancellationToken = default) => outage.RunAsync(async () =>
    {
        // In ordinal name order, like a status change takes its two counters: a delete in the order of the table would hold one
        // counter of a change while it waits for the other, and deadlock with it.
        await dataSource.ExecuteAsync("""DELETE FROM "CoordinationCounters" WHERE "Name" IN (SELECT "Name" FROM "CoordinationCounters" ORDER BY "Name" COLLATE "C" FOR UPDATE)""", cancellationToken);
        await dataSource.ExecuteAsync("""DELETE FROM "CoordinationTimeline" """, cancellationToken);

        _logger.Information("All statistics counters reset (including timeline and duration)");
    });

    /// <inheritdoc/>
    public async Task SyncCountersFromDatabaseAsync(IMilvaBulkDbContextBase context, CancellationToken cancellationToken = default)
    {
        var snapshot = await StatsDatabaseSnapshot.LoadAsync(context, cancellationToken);

        if (snapshot == null)
        {
            _logger.Warning("No data returned from database for stats sync");
            return;
        }

        var values = new Dictionary<string, long>
        {
            [_total] = snapshot.TotalExecutions,
            ["Queued"] = snapshot.QueuedJobs,
            ["Running"] = snapshot.RunningJobs,
            ["Completed"] = snapshot.GetCompletedJobs(),
            ["Failed"] = snapshot.FailedJobs,
            ["Cancelled"] = snapshot.CancelledJobs,
            ["TimedOut"] = snapshot.TimedOutJobs,
            ["Unknown"] = snapshot.UnknownJobs,
            [_durationSum] = snapshot.TotalDuration,
            [_durationCount] = snapshot.DurationCount
        };

        await dataSource.InLockedTransactionAsync(_lockName, async connection =>
        {
            await using var command = connection.Command("""
                INSERT INTO "CoordinationCounters" ("Name", "Value")
                SELECT n, v FROM unnest(@names, @values) AS t(n, v) ORDER BY n COLLATE "C"
                ON CONFLICT ("Name") DO UPDATE SET "Value" = EXCLUDED."Value"
                """, ("names", values.Keys.ToArray()), ("values", values.Values.ToArray()));

            return await command.ExecuteNonQueryAsync(cancellationToken);
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public Task TrackExecutionAsync(Guid occurrenceId, CancellationToken cancellationToken = default) => TrackExecutionsAsync([occurrenceId], cancellationToken);

    /// <inheritdoc/>
    public Task TrackExecutionsAsync(List<Guid> occurrenceIds, CancellationToken cancellationToken = default) => outage.RunAsync(async () =>
    {
        if (occurrenceIds is not { Count: > 0 })
            return;

        // Rows older than five minutes are removed by PostgresCoordinationCleanupService.
        await dataSource.ExecuteAsync("""
            INSERT INTO "CoordinationTimeline" ("OccurrenceId", "At")
            SELECT id, clock_timestamp() FROM unnest(@ids) AS id ORDER BY id
            ON CONFLICT ("OccurrenceId") DO UPDATE SET "At" = EXCLUDED."At"
            """, cancellationToken, ("ids", occurrenceIds.Distinct().ToArray()));
    });

    /// <inheritdoc/>
    public Task TrackDurationAsync(long durationMs, CancellationToken cancellationToken = default) => outage.RunAsync(() =>
        AddAllAsync([(_durationSum, durationMs), (_durationCount, 1)], cancellationToken));

    /// <inheritdoc/>
    public Task<double> GetExecutionsPerMinuteAsync(CancellationToken cancellationToken = default) => outage.RunAsync<double>(async () =>
        await dataSource.ScalarAsync<long>("""SELECT COUNT(*) FROM "CoordinationTimeline" WHERE "At" >= clock_timestamp() - interval '1 minute'""", cancellationToken), default);

    /// <inheritdoc/>
    public async Task<double?> GetAverageDurationAsync(CancellationToken cancellationToken = default)
    {
        var statistics = await GetStatisticsAsync(cancellationToken);

        var count = statistics.GetValueOrDefault(_durationCount);

        return count == 0 ? null : (double)statistics[_durationSum] / count;
    }

    private Task AddAsync(string name, long delta, CancellationToken cancellationToken)
        => dataSource.ExecuteAsync(_addSql, cancellationToken, ("name", name), ("delta", delta));

    // Both or neither. Rows are locked in name order, so opposite transitions cannot deadlock.
    private async Task AddAllAsync((string Name, long Delta)[] changes, CancellationToken cancellationToken)
    {
        await using var connection = await dataSource.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        foreach (var (name, delta) in changes.Where(c => c.Name != null).OrderBy(c => c.Name, StringComparer.Ordinal))
        {
            await using var command = connection.Command(_addSql, ("name", name), ("delta", delta));

            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private static string NameOf(JobOccurrenceStatus status) => status switch
    {
        JobOccurrenceStatus.Queued => "Queued",
        JobOccurrenceStatus.Running => "Running",
        JobOccurrenceStatus.Completed => "Completed",
        JobOccurrenceStatus.Failed => "Failed",
        JobOccurrenceStatus.Cancelled => "Cancelled",
        JobOccurrenceStatus.TimedOut => "TimedOut",
        JobOccurrenceStatus.Unknown => "Unknown",
        _ => null
    };
}
