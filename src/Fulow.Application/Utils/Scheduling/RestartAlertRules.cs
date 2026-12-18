using Fulow.Application.Dtos.AlertingDtos;
using Milvasoft.Fulow.Sdk.Models;

namespace Fulow.Application.Utils.Scheduling;

/// <summary>
/// Keeps a restart from turning into a flood of alerts.
/// </summary>
/// <remarks>
/// When the API or a worker host restarts, every worker instance stops heartbeating at once and every job due in
/// the gap is overdue at once. Alerting each of them separately told the same story dozens of times (and once per
/// recipient). A worker that is back, with a new instance or the same one, is not disconnected, and jobs missed together are one
/// event: these rules decide both.
/// </remarks>
public static class RestartAlertRules
{
    /// <summary>
    /// How long a dead worker instance waits for its worker to come back before it is reported as disconnected.
    /// </summary>
    public static readonly TimeSpan DisconnectGrace = TimeSpan.FromSeconds(60);

    /// <summary>
    /// From this many misfires found in one scan they are reported as a single summary alert.
    /// </summary>
    public const int MisfireSummaryThreshold = 3;

    /// <summary>
    /// How many job names a misfire summary lists before it says "and N more".
    /// </summary>
    public const int MisfireSummaryMaxNames = 10;

    /// <summary>
    /// Whether <paramref name="worker"/> has a live instance: one whose last heartbeat is within
    /// <paramref name="heartbeatTimeoutSeconds"/> of <paramref name="now"/>. It may be the one that was found dead: when
    /// only its heartbeats were held up (a slow database or disk, a lost connection), it goes on under the same id.
    /// </summary>
    public static bool IsBack(CachedWorker worker, DateTime now, double heartbeatTimeoutSeconds)
        => worker?.Instances?.Any(i => i.LastHeartbeat != default
                                       && (now - i.LastHeartbeat).TotalSeconds <= heartbeatTimeoutSeconds) == true;

    /// <summary>
    /// The alerts for the misfires one scan found: one per job when there are few, otherwise one summary per project.
    /// </summary>
    public static List<AlertPayload> BuildMisfireAlerts(IReadOnlyList<Misfire> misfires, DateTime now)
    {
        if (misfires.Count == 0)
            return [];

        if (misfires.Count < MisfireSummaryThreshold)
            return [.. misfires.Select(m => Single(m, now))];

        return [.. misfires.GroupBy(m => m.ProjectId).Select(g => Summary([.. g], now))];
    }

    private static AlertPayload Single(Misfire misfire, DateTime now)
    {
        var lateSeconds = (int)(now - misfire.ScheduledAt).TotalSeconds;

        return new AlertPayload
        {
            Title = "Job misfired",
            Message = $"Job '{misfire.DisplayName}' missed its scheduled run at {misfire.ScheduledAt:yyyy-MM-dd HH:mm:ss} UTC (late by {lateSeconds}s).",
            Severity = AlertSeverity.Warning,
            Source = "JobMisfireMonitor",
            ActionLink = $"/jobs/{misfire.JobId}",
            ProjectId = misfire.ProjectId,
            AdditionalData = new { jobId = misfire.JobId, scheduledAt = misfire.ScheduledAt, lateSeconds }
        };
    }

    private static AlertPayload Summary(List<Misfire> misfires, DateTime now)
    {
        var ordered = misfires.OrderBy(m => m.ScheduledAt).ToList();
        var earliest = ordered[0].ScheduledAt;
        var latest = ordered[^1].ScheduledAt;
        var names = ordered.Select(m => m.DisplayName).Distinct().ToList();
        var listed = string.Join(", ", names.Take(MisfireSummaryMaxNames));
        var more = names.Count > MisfireSummaryMaxNames ? $" and {names.Count - MisfireSummaryMaxNames} more" : string.Empty;
        var window = earliest == latest
            ? $"at {earliest:yyyy-MM-dd HH:mm:ss} UTC"
            : $"between {earliest:yyyy-MM-dd HH:mm:ss} and {latest:HH:mm:ss} UTC";

        return new AlertPayload
        {
            Title = "Jobs misfired",
            Message = $"{misfires.Count} job runs scheduled {window} were not dispatched on time, most likely because the scheduler or their workers were down: {listed}{more}. " +
                      "Each job's missed-run policy decides whether they run late.",
            Severity = AlertSeverity.Warning,
            Source = "JobMisfireMonitor",
            ActionLink = "/jobs",
            ProjectId = misfires[0].ProjectId,
            AdditionalData = new
            {
                count = misfires.Count,
                from = earliest,
                to = latest,
                maxLateSeconds = (int)(now - earliest).TotalSeconds,
                jobIds = ordered.Select(m => m.JobId).Distinct().ToList()
            }
        };
    }

    /// <summary>
    /// One overdue run found by the misfire monitor.
    /// </summary>
    /// <param name="JobId">The job.</param>
    /// <param name="DisplayName">Its display name, or its id when it has none.</param>
    /// <param name="ProjectId">Its project.</param>
    /// <param name="ScheduledAt">When it should have run, UTC.</param>
    public sealed record Misfire(Guid JobId, string DisplayName, int? ProjectId, DateTime ScheduledAt);
}
