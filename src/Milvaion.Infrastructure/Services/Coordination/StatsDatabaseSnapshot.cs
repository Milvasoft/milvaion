using Microsoft.EntityFrameworkCore;
using Milvasoft.DataAccess.EfCore.Bulk;

namespace Milvaion.Infrastructure.Services.Coordination;

/// <summary>
/// Reads the dashboard counters from the database, to seed or repair the shared counters.
/// </summary>
internal static class StatsDatabaseSnapshot
{
    /// <summary>Tables with fewer rows than this are counted exactly.</summary>
    public const int ExactCountRows = 500_000;

    public static async Task<StatsSyncDto> LoadAsync(IMilvaBulkDbContextBase context, CancellationToken cancellationToken)
    {
        var sevenDaysAgo = DateTime.UtcNow.AddDays(-7);

        // Counts are estimated from the planner's statistics, not COUNT(*): at tens of millions
        // of rows an exact count is a multi-second scan, while pg_class.reltuples (all-time total)
        // and pg_stats' most-common-values (per-status share) are read straight from the catalog
        // in constant time, regardless of table size. This is approximate but self-heals the
        // counters, and the real-time increments keep the live deltas accurate between syncs.
        // Autovacuum's ANALYZE keeps these statistics fresh.
        //
        // Below ExactCountRows rows the statistics are no cheaper than counting, and they lag behind: autovacuum analyses
        // a small table rarely. Such a table is counted exactly.
        //
        // A status that is too rare to appear in the most-common-values list, or all of them while the table was never
        // analysed, would read as zero and its rows as completed. Those rows are few and the status is the first column of
        // an index, so they are counted exactly. Queued and Running are always counted: they change too fast for an estimate.
        //
        // Duration stays an exact aggregate over a 7-day window - it needs real sums, and that
        // window is small and cheap.
        var sql = @"
             WITH est AS (
                 SELECT reltuples::double precision AS rows FROM pg_class WHERE oid = '""JobOccurrences""'::regclass
             ),
             tbl AS (
                 -- Estimate from planner stats on large tables (instant); count a small or never analysed one.
                 SELECT CASE WHEN (SELECT rows FROM est) >= {1} THEN (SELECT rows FROM est)
                             ELSE (SELECT COUNT(*)::double precision FROM ""JobOccurrences"")
                        END AS total,
                        (SELECT rows FROM est) < {1} AS exact
             ),
             mcv AS (
                 SELECT u.v AS status, u.f AS freq
                 FROM pg_stats s
                 CROSS JOIN LATERAL unnest(s.most_common_vals::text::text[], s.most_common_freqs) AS u(v, f)
                 WHERE s.tablename = 'JobOccurrences'
                   AND s.attname = 'Status'
                   AND s.schemaname = (SELECT n.nspname
                                       FROM pg_class c
                                       JOIN pg_namespace n ON n.oid = c.relnamespace
                                       WHERE c.oid = '""JobOccurrences""'::regclass)
             ),
             dur AS (
                 SELECT
                     COALESCE(SUM(""DurationMs"") FILTER (WHERE ""Status"" = 2 AND ""DurationMs"" IS NOT NULL), 0) AS total_duration,
                     COUNT(*) FILTER (WHERE ""Status"" = 2 AND ""DurationMs"" IS NOT NULL) AS duration_count
                 FROM ""JobOccurrences""
                 WHERE ""CreatedAt"" >= {0}
             )
             SELECT
                 (SELECT total FROM tbl)::bigint AS ""TotalExecutions"",
                 (SELECT COUNT(*) FROM ""JobOccurrences"" WHERE ""Status"" = 0)::bigint AS ""QueuedJobs"",
                 (SELECT COUNT(*) FROM ""JobOccurrences"" WHERE ""Status"" = 1)::bigint AS ""RunningJobs"",
                 COALESCE(CASE WHEN NOT (SELECT exact FROM tbl) THEN (SELECT t.total * m.freq FROM tbl t, mcv m WHERE m.status = '3') END, (SELECT COUNT(*) FROM ""JobOccurrences"" WHERE ""Status"" = 3))::bigint AS ""FailedJobs"",
                 COALESCE(CASE WHEN NOT (SELECT exact FROM tbl) THEN (SELECT t.total * m.freq FROM tbl t, mcv m WHERE m.status = '4') END, (SELECT COUNT(*) FROM ""JobOccurrences"" WHERE ""Status"" = 4))::bigint AS ""CancelledJobs"",
                 COALESCE(CASE WHEN NOT (SELECT exact FROM tbl) THEN (SELECT t.total * m.freq FROM tbl t, mcv m WHERE m.status = '5') END, (SELECT COUNT(*) FROM ""JobOccurrences"" WHERE ""Status"" = 5))::bigint AS ""TimedOutJobs"",
                 COALESCE(CASE WHEN NOT (SELECT exact FROM tbl) THEN (SELECT t.total * m.freq FROM tbl t, mcv m WHERE m.status = '6') END, (SELECT COUNT(*) FROM ""JobOccurrences"" WHERE ""Status"" = 6))::bigint AS ""UnknownJobs"",
                 COALESCE(CASE WHEN NOT (SELECT exact FROM tbl) THEN (SELECT t.total * m.freq FROM tbl t, mcv m WHERE m.status = '7') END, (SELECT COUNT(*) FROM ""JobOccurrences"" WHERE ""Status"" = 7))::bigint AS ""SkippedJobs"",
                 dur.total_duration::bigint AS ""TotalDuration"",
                 dur.duration_count::bigint AS ""DurationCount"",
                 0::bigint AS ""RecentCount""
             FROM dur";

        return await context.Database.SqlQueryRaw<StatsSyncDto>(sql, sevenDaysAgo, ExactCountRows).FirstOrDefaultAsync(cancellationToken);
    }
}

/// <summary>
/// DTO for stats sync query result.
/// </summary>
internal class StatsSyncDto
{
    public long TotalExecutions { get; set; }
    public long QueuedJobs { get; set; }
    public long RunningJobs { get; set; }
    public long FailedJobs { get; set; }
    public long CancelledJobs { get; set; }
    public long TimedOutJobs { get; set; }
    public long UnknownJobs { get; set; }
    public long SkippedJobs { get; set; }
    public long TotalDuration { get; set; }
    public long DurationCount { get; set; }
    public long RecentCount { get; set; }

    /// <summary>Everything that is in no other status.</summary>
    public long GetCompletedJobs() => Math.Max(0, TotalExecutions - QueuedJobs - RunningJobs - FailedJobs - CancelledJobs - TimedOutJobs - UnknownJobs - SkippedJobs);
}