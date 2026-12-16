using Milvaion.Application.Dtos.ExclusionCalendarDtos;
using Milvasoft.Attributes.Annotations;
using System.Linq.Expressions;
using System.Text.Json.Serialization;

namespace Milvaion.Application.Dtos.ScheduledJobDtos;

/// <summary>
/// Data transfer object for scheduledjob details.
/// </summary>
[Translate]
[ExcludeFromMetadata]
public class ScheduledJobDetailDto : MilvaionBaseDto<Guid>
{
    /// <summary>
    /// Display name of the scheduled job.
    /// </summary>
    public string DisplayName { get; set; }

    /// <summary>
    /// Description of the scheduled job.
    /// </summary>
    public string Description { get; set; }

    /// <summary>
    /// Comma separated Tags of the scheduled job.
    /// </summary>
    public string Tags { get; set; }

    /// <summary>
    /// Target worker ID that should execute this job.
    /// </summary>
    public string WorkerId { get; set; }

    /// <summary>
    /// Type identifier for the job handler (e.g., "SendEmailJob", "ProcessOrderJob").
    /// </summary>
    public string JobType { get; set; }

    /// <summary>
    /// JSON serialized payload data required for job execution.
    /// </summary>
    public string JobData { get; set; }

    /// <summary>
    /// Scheduled execution time (UTC). Dispatcher will trigger the job at or after this time.
    /// </summary>
    /// <remarks>
    /// The configured start time, not the next run of a recurring job - the live schedule
    /// lives in Redis. See the Upcoming Executions screen for what will actually run.
    /// </remarks>
    public DateTime? ExecuteAt { get; set; }

    /// <summary>
    /// When a one-time job was dispatched (UTC). Null for recurring jobs and for one-time
    /// jobs that have not run yet.
    /// </summary>
    public DateTime? CompletedAt { get; set; }

    /// <summary>
    /// Cron expression for recurring job scheduling (e.g., "0 9 * * MON" for every Monday at 9 AM).
    /// Supports standard cron format (minute, hour, day of month, month, day of week).
    /// If null, the job is a one-time job that executes at ExecuteAt and is not rescheduled.
    /// </summary>
    public string CronExpression { get; set; }

    /// <summary>
    /// Indicates whether the job is active and should be processed by the dispatcher.
    /// Inactive jobs are skipped during scheduling. Users can toggle this via dashboard.
    /// </summary>
    public bool IsActive { get; set; }

    /// <summary>
    /// Defines behavior when a job is triggered while a previous occurrence is still running.
    /// </summary>
    public ConcurrentExecutionPolicy ConcurrentExecutionPolicy { get; set; }

    /// <summary>
    /// Concurrency key expression.
    /// </summary>
    public string ConcurrencyKey { get; set; }

    /// <summary>
    /// Runs of one key that may be active at once.
    /// </summary>
    public int? MaxConcurrentRuns { get; set; }

    /// <summary>
    /// Shared concurrency group.
    /// </summary>
    public string ConcurrencyGroup { get; set; }

    /// <summary>
    /// Rate limits each run spends from.
    /// </summary>
    public List<RateLimitUse> RateLimits { get; set; }

    /// <summary>
    /// Information about record audit.
    /// </summary>
    public AuditDto<Guid> AuditInfo { get; set; }

    /// <summary>
    /// Total execution duration in milliseconds.
    /// Calculated as (EndTime - StartTime).
    /// </summary>
    public double? AvarageDuration { get; set; }

    /// <summary>
    /// Success rate percentage.
    /// </summary>
    public long? SuccessRate { get; set; }

    /// <summary>
    /// Total execution count.
    /// </summary>
    public long? TotalExecutions { get; set; }

    /// <summary>
    /// Job-specific zombie timeout in minutes.
    /// If set, occurrences stuck in Queued status longer than this will be marked as Failed.
    /// If null, global ZombieDetector timeout (10 minutes) is used.
    /// Useful for long-running jobs that need higher timeout thresholds.
    /// </summary>
    public int? ZombieTimeoutMinutes { get; set; }

    /// <summary>
    /// Job-specific execution timeout in seconds.
    /// If set, worker will cancel the job after this duration and mark it as TimedOut.
    /// If null, worker's JobConsumerConfig.ExecutionTimeoutSeconds is used as fallback.
    /// Default: null (use worker config, typically 3600 seconds = 1 hour).
    /// </summary>
    public int? ExecutionTimeoutSeconds { get; set; }

    /// <summary>
    /// Version of the job associated with this scheduled job.
    /// </summary>
    public int Version { get; set; }

    /// <summary>
    /// Versions of the job associated with this scheduled job.
    /// </summary>
    public List<string> JobVersions { get; set; }

    /// <summary>
    /// Auto disable settings for the scheduled job.
    /// </summary>
    public JobAutoDisableSettings AutoDisableSettings { get; set; }

    /// <summary>
    /// Information about the external job associated with this scheduled job.
    /// </summary>
    public ExternalJobInfoDto ExternalJobInfo { get; set; }

    /// <summary>
    /// IANA time zone the cron expression is evaluated in.
    /// </summary>
    public string TimeZoneId { get; set; }

    /// <summary>
    /// What happens to runs missed while the scheduler was down.
    /// </summary>
    public MissedRunPolicy MissedRunPolicy { get; set; }

    /// <summary>
    /// Maximum catch-up runs when <see cref="MissedRunPolicy"/> is RunAll.
    /// </summary>
    public int MaxCatchUpRuns { get; set; }

    /// <summary>
    /// Dispatch priority, 0 (lowest) to 9 (highest).
    /// </summary>
    public int Priority { get; set; }

    /// <summary>
    /// Ids of the exclusion calendars the job honours.
    /// </summary>
    public List<Guid> ExclusionCalendarIds { get; set; }

    /// <summary>
    /// The exclusion calendars the job honours, with their names. Ids whose calendar no longer exists are left out.
    /// </summary>
    public List<ExclusionCalendarRefDto> ExclusionCalendars { get; set; }

    /// <summary>
    /// The workflow whose inline step this job carries out; null for a job of its own. Such a job is changed through its
    /// workflow, or promoted to a job of its own there.
    /// </summary>
    public Guid? OwnerWorkflowId { get; set; }

    /// <summary>
    /// The step of <see cref="OwnerWorkflowId"/> this job carries out.
    /// </summary>
    public Guid? OwnerStepId { get; set; }

    /// <summary>
    /// Projection expression for mapping ScheduledJob scheduledjob to ScheduledJobDetailDto.
    /// </summary>
    [JsonIgnore]
    [ExcludeFromMetadata]
    public static Expression<Func<ScheduledJob, ScheduledJobDetailDto>> Projection { get; } = r => new ScheduledJobDetailDto
    {
        Id = r.Id,
        DisplayName = r.DisplayName,
        Description = r.Description,
        Tags = r.Tags,
        WorkerId = r.WorkerId,
        JobType = r.JobNameInWorker,
        JobData = r.JobData,
        ExecuteAt = r.ExecuteAt,
        CompletedAt = r.CompletedAt,
        CronExpression = r.CronExpression,
        IsActive = r.IsActive,
        ConcurrentExecutionPolicy = r.ConcurrentExecutionPolicy,
        ConcurrencyKey = r.ConcurrencyKey,
        MaxConcurrentRuns = r.MaxConcurrentRuns,
        ConcurrencyGroup = r.ConcurrencyGroup,
        RateLimits = r.RateLimits,
        AvarageDuration = r.Occurrences.Average(o => o.DurationMs),
        SuccessRate = r.Occurrences.Count == 0 ? 0 : r.Occurrences.Count(o => o.Status == JobOccurrenceStatus.Completed) * 100 / r.Occurrences.Count,
        TotalExecutions = r.Occurrences.Count,
        ZombieTimeoutMinutes = r.ZombieTimeoutMinutes,
        ExecutionTimeoutSeconds = r.ExecutionTimeoutSeconds,
        Version = r.Version,
        JobVersions = r.JobVersions,
        AutoDisableSettings = r.AutoDisableSettings,
        TimeZoneId = r.TimeZoneId,
        MissedRunPolicy = r.MissedRunPolicy,
        MaxCatchUpRuns = r.MaxCatchUpRuns,
        Priority = r.Priority,
        ExclusionCalendarIds = r.ExclusionCalendarIds,
        OwnerWorkflowId = r.OwnerWorkflowId,
        OwnerStepId = r.OwnerStepId,
        ExternalJobInfo = r.IsExternal ? new ExternalJobInfoDto
        {
            ExternalJobId = r.ExternalJobId,
            IsExternal = r.IsExternal,
        } : null,
        AuditInfo = new AuditDto<Guid>(r)
    };
}
