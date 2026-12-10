using Milvasoft.Attributes.Annotations;
using System.Linq.Expressions;
using System.Text.Json.Serialization;

namespace Milvaion.Application.Dtos.ScheduledJobDtos;

/// <summary>
/// Data transfer object for scheduledjob list.
/// </summary>
[Translate]
public class JobOccurrenceListDto : MilvaionBaseDto<Guid>
{
    /// <summary>
    /// Parent job identifier.
    /// </summary>
    public Guid JobId { get; set; }

    /// <summary>
    /// Job display name of job.
    /// </summary>
    public string JobDisplayName { get; set; }

    /// <summary>
    /// Tags of job.
    /// </summary>
    public string JobTags { get; set; }

    /// <summary>
    /// Type name of job.
    /// </summary>
    public string JobName { get; set; }

    /// <summary>
    /// Correlation ID for distributed tracing across services.
    /// Used for log aggregation and cross-system tracking.
    /// </summary>
    public Guid CorrelationId { get; set; }

    /// <summary>
    /// Identifier of the worker that processed this execution.
    /// (e.g., "worker-01", "container-abc123").
    /// </summary>
    public string WorkerId { get; set; }

    /// <summary>
    /// Current status of this execution.
    /// </summary>
    public JobOccurrenceStatus Status { get; set; }

    /// <summary>
    /// The run of the workflow whose step this is; null for an occurrence of the job alone.
    /// </summary>
    public Guid? WorkflowRunId { get; set; }

    /// <summary>
    /// Where the step stands in its run: a step that waits for the steps before it is still <c>Queued</c> as an
    /// occurrence, but <c>Pending</c> or <c>Delayed</c> here. Null for an occurrence of the job alone.
    /// </summary>
    public WorkflowStepStatus? StepStatus { get; set; }

    /// <summary>
    /// Timestamp when job execution started (UTC).
    /// </summary>
    public DateTime? StartTime { get; set; }

    /// <summary>
    /// Timestamp when job execution finished (UTC).
    /// </summary>
    public DateTime? EndTime { get; set; }

    /// <summary>
    /// Total execution duration in milliseconds.
    /// Calculated as (EndTime - StartTime).
    /// </summary>
    public long? DurationMs { get; set; }

    /// <summary>
    /// Timestamp when this occurrence record was created (UTC).
    /// </summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// When the workflow run of this step is scheduled to start, while that run has not started yet. Such a step is
    /// Queued because its run waits for this time, not because a worker is late. Null otherwise.
    /// </summary>
    public DateTime? ScheduledAt { get; set; }

    /// <summary>
    /// Projection expression for mapping ScheduledJob scheduledjob to ScheduledJobListDto.
    /// </summary>
    [JsonIgnore]
    [ExcludeFromMetadata]
    public static Expression<Func<JobOccurrence, JobOccurrenceListDto>> Projection { get; } = r => new JobOccurrenceListDto
    {
        Id = r.Id,
        JobId = r.JobId,
        JobName = r.JobName,
        JobDisplayName = r.JobDisplayName,
        CorrelationId = r.CorrelationId,
        WorkerId = r.WorkerId,
        Status = r.Status,
        WorkflowRunId = r.WorkflowRunId,
        StepStatus = r.StepStatus,
        StartTime = r.StartTime,
        EndTime = r.EndTime,
        DurationMs = r.DurationMs,
        CreatedAt = r.CreatedAt,
        ScheduledAt = r.WorkflowRun != null && r.WorkflowRun.Status == WorkflowStatus.Pending ? r.WorkflowRun.ScheduledAt : null
    };
}
