using Microsoft.EntityFrameworkCore;
using Milvasoft.DataAccess.EfCore.Bulk;

namespace Milvaion.Infrastructure.Services.Coordination;

/// <summary>
/// Reads the dashboard counters from the database, to seed or repair the shared counters.
/// </summary>
internal static class StatsDatabaseSnapshot
{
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
        // Queued and Running are the exception: they are too rare to appear in the most-common-values
        // list, where a missing status would read as zero. Those rows are few, so they are counted exactly.
        //
        // Duration stays an exact aggregate over a 7-day window - it needs real sums, and that
        // window is small and cheap.
        var sql = @"
             WITH tbl AS (
                 -- Estimate from planner stats on large tables (instant), but fall back to an
                 -- exact count when the table has never been analysed (reltuples <= 0: fresh or
                 -- just-created), which only happens while it is still small and cheap to count.
                 SELECT CASE WHEN reltuples > 0 THEN reltuples::double precision
                             ELSE (SELECT COUNT(*)::double precision FROM ""JobOccurrences"")
                        END AS total
                 FROM pg_class
                 WHERE oid = '""JobOccurrences""'::regclass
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
                 COALESCE((SELECT t.total * m.freq FROM tbl t, mcv m WHERE m.status = '3'), 0)::bigint AS ""FailedJobs"",
                 COALESCE((SELECT t.total * m.freq FROM tbl t, mcv m WHERE m.status = '4'), 0)::bigint AS ""CancelledJobs"",
                 COALESCE((SELECT t.total * m.freq FROM tbl t, mcv m WHERE m.status = '5'), 0)::bigint AS ""TimedOutJobs"",
                 COALESCE((SELECT t.total * m.freq FROM tbl t, mcv m WHERE m.status = '6'), 0)::bigint AS ""UnknownJobs"",
                 dur.total_duration::bigint AS ""TotalDuration"",
                 dur.duration_count::bigint AS ""DurationCount"",
                 0::bigint AS ""RecentCount""
             FROM dur";

        return await context.Database.SqlQueryRaw<StatsSyncDto>(sql, sevenDaysAgo).FirstOrDefaultAsync(cancellationToken);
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
    public long TotalDuration { get; set; }
    public long DurationCount { get; set; }
    public long RecentCount { get; set; }

    /// <summary>Everything that is in no other status.</summary>
    public long GetCompletedJobs() => Math.Max(0, TotalExecutions - QueuedJobs - RunningJobs - FailedJobs - CancelledJobs - TimedOutJobs - UnknownJobs);
}