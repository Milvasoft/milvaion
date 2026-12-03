using Milvasoft.Attributes.Annotations;
using System.Linq.Expressions;
using System.Text.Json.Serialization;

namespace Milvaion.Application.Dtos.WorkflowDtos;

/// <summary>
/// Data transfer object for workflow list.
/// </summary>
[Translate]
public class WorkflowListDto : MilvaionBaseDto<Guid>
{
    /// <summary>
    /// Display name of the workflow.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// Description of the workflow.
    /// </summary>
    public string Description { get; set; }

    /// <summary>
    /// Tags for categorization.
    /// </summary>
    public string Tags { get; set; }

    /// <summary>
    /// Whether this workflow is active.
    /// </summary>
    public bool IsActive { get; set; }

    /// <summary>
    /// Failure handling strategy.
    /// </summary>
    public WorkflowFailureStrategy FailureStrategy { get; set; }

    /// <summary>
    /// Version of the workflow.
    /// </summary>
    public int Version { get; set; }

    /// <summary>
    /// Whether there is a draft that is not published.
    /// </summary>
    public bool HasDraft { get; set; }

    /// <summary>
    /// Number of steps in the workflow.
    /// </summary>
    public int StepCount { get; set; }

    /// <summary>
    /// Cron expression for automatic recurring execution.
    /// </summary>
    public string CronExpression { get; set; }

    /// <summary>
    /// Whether AI clients (the MCP server, agents) may start the workflow as a tool.
    /// </summary>
    public bool ExposeAsTool { get; set; }

    /// <summary>
    /// Maximum reruns of a step at the time its job asked for (retry-after), per step and run.
    /// </summary>
    public int MaxRetryAfter { get; set; }

    /// <summary>
    /// Time zone of the cron expression. Null means UTC.
    /// </summary>
    public string TimeZoneId { get; set; }

    /// <summary>
    /// When the cron schedule last triggered it.
    /// </summary>
    public DateTime? LastScheduledRunAt { get; set; }

    /// <summary>
    /// When it runs next: by its cron schedule, if it is active, or as a run that is scheduled for later.
    /// </summary>
    public DateTime? NextRunAt { get; set; }

    /// <summary>
    /// Its last runs, newest first. Runs scheduled for later are not among them.
    /// </summary>
    [ExcludeFromMetadata]
    public List<WorkflowRecentRunDto> RecentRuns { get; set; } = [];

    /// <summary>
    /// Average duration of the finished runs in <see cref="RecentRuns"/>.
    /// </summary>
    public long? AverageDurationMs { get; set; }

    /// <summary>
    /// Projection expression.
    /// </summary>
    [JsonIgnore]
    [ExcludeFromMetadata]
    public static Expression<Func<Workflow, WorkflowListDto>> Projection { get; } = w => new WorkflowListDto
    {
        Id = w.Id,
        Name = w.Name,
        Description = w.Description,
        Tags = w.Tags,
        IsActive = w.IsActive,
        FailureStrategy = w.FailureStrategy,
        Version = w.Version,
        HasDraft = w.DraftDefinition != null,
        StepCount = w.Definition.Steps.Count,
        CronExpression = w.CronExpression,
        ExposeAsTool = w.ExposeAsTool,
        MaxRetryAfter = w.MaxRetryAfter,
        TimeZoneId = w.TimeZoneId,
        LastScheduledRunAt = w.LastScheduledRunAt,
    };
}

/// <summary>
/// A run in the workflow list.
/// </summary>
[ExcludeFromMetadata]
public class WorkflowRecentRunDto
{
    /// <summary>
    /// Run id.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Status.
    /// </summary>
    public WorkflowStatus Status { get; set; }

    /// <summary>
    /// When it started.
    /// </summary>
    public DateTime? StartTime { get; set; }

    /// <summary>
    /// How long it took, once it has finished.
    /// </summary>
    public long? DurationMs { get; set; }
}
