using Milvasoft.Attributes.Annotations;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using System.Linq.Expressions;

namespace Milvasoft.Milvaion.Sdk.Domain;

/// <summary>
/// Represents a single execution instance of a workflow.
/// Tracks the lifecycle of the entire workflow DAG execution.
/// </summary>
[Table(SchedulerTableNames.WorkflowRuns)]
[DontIndexCreationDate]
public class WorkflowRun : CreationAuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project. See <see cref="IProjectScoped"/>.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// Parent workflow definition ID.
    /// </summary>
    [Required]
    public Guid WorkflowId { get; set; }

    /// <summary>
    /// Workflow version at execution time.
    /// </summary>
    public int WorkflowVersion { get; set; }

    /// <summary>
    /// Correlation ID for distributed tracing across all steps.
    /// </summary>
    [Required]
    public Guid CorrelationId { get; set; }

    /// <summary>
    /// Current status of this workflow run.
    /// </summary>
    [Required]
    public WorkflowStatus Status { get; set; } = WorkflowStatus.Pending;

    /// <summary>
    /// Timestamp when the workflow run started.
    /// </summary>
    public DateTime? StartTime { get; set; }

    /// <summary>
    /// Time a run triggered for later starts at (UTC). Null means the run starts as soon as the engine picks it up.
    /// Until then the run stays <see cref="WorkflowStatus.Pending"/>; it can be rescheduled or cancelled.
    /// </summary>
    public DateTime? ScheduledAt { get; set; }

    /// <summary>
    /// Timestamp when the workflow run ended.
    /// </summary>
    public DateTime? EndTime { get; set; }

    /// <summary>
    /// Total duration in milliseconds.
    /// </summary>
    public long? DurationMs { get; set; }

    /// <summary>
    /// Trigger reason / description.
    /// </summary>
    [MaxLength(500)]
    public string TriggerReason { get; set; }

    /// <summary>
    /// Input of the run, as JSON. Expressions read it as <c>input</c>. Null when the run has none.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public string Input { get; set; }

    /// <summary>
    /// The run this one repeats. Null for a run that is not a rerun.
    /// </summary>
    public Guid? RerunOfRunId { get; set; }

    /// <summary>
    /// When the alert about the missed deadline was raised. See <see cref="Workflow.DeadlineSeconds"/>.
    /// </summary>
    public DateTime? DeadlineAlertedAt { get; set; }

    /// <summary>
    /// The run whose SubWorkflow or ForEach step started this one. Null for a run that was not started by a step.
    /// </summary>
    public Guid? ParentRunId { get; set; }

    /// <summary>
    /// The step of <see cref="ParentRunId"/> that started this run.
    /// </summary>
    public Guid? ParentStepId { get; set; }

    /// <summary>
    /// The iteration of that step: 0 for a SubWorkflow, the item number (from 1) for a ForEach.
    /// </summary>
    public int? ParentIteration { get; set; }

    /// <summary>
    /// How deep the run is nested: 0 for a run that was not started by a step.
    /// </summary>
    public int Depth { get; set; }

    /// <summary>
    /// The event trigger that started the run. Null for runs started otherwise.
    /// </summary>
    public Guid? TriggerId { get; set; }

    /// <summary>
    /// How many flow triggers led to this run: 0 for a run that no flow trigger started, one more than the run (or the
    /// run of the job) whose end started it otherwise. Flow triggers stop at a limit, so a cycle of them ends.
    /// </summary>
    public int TriggerDepth { get; set; }

    /// <summary>
    /// When the engine should look at the run next: something happened, or a timer of the run is due. Null when it waits
    /// for something to happen. An engine instance that claims the run clears it.
    /// </summary>
    public DateTime? NextEvaluationAt { get; set; }

    /// <summary>
    /// When an engine instance last finished looking at the run.
    /// </summary>
    public DateTime? EvaluatedAt { get; set; }

    /// <summary>
    /// Engine instance that works on the run, until <see cref="ClaimExpiresAt"/>.
    /// </summary>
    [MaxLength(200)]
    public string ClaimedBy { get; set; }

    /// <summary>
    /// When the claim of <see cref="ClaimedBy"/> ends. Another instance may take the run after it.
    /// </summary>
    public DateTime? ClaimExpiresAt { get; set; }

    /// <summary>
    /// Error message if the workflow failed.
    /// </summary>
    public string Error { get; set; }

    /// <summary>
    /// Value of the workflow's concurrency key for this run, set when it starts. Null without a key.
    /// </summary>
    [MaxLength(500)]
    public string ConcurrencyKey { get; set; }

    /// <summary>
    /// The workflow's shared concurrency group when the run started, <c>{projectId}:{name}</c>. Null for none.
    /// </summary>
    [MaxLength(150)]
    public string ConcurrencyGroup { get; set; }

    /// <summary>
    /// Per-step job data overrides provided at trigger time.
    /// Key is the <see cref="WorkflowStepDefinition.Id"/> (WorkflowStepId), value is JSON job data.
    /// Merged on top of base job data, design-time <see cref="WorkflowStepDefinition.JobDataOverride"/>,
    /// and <see cref="GlobalJobData"/> — highest priority at dispatch time.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public Dictionary<Guid, string> StepJobData { get; set; }

    /// <summary>
    /// A test run from the editor: it runs <see cref="TestDefinition"/>, a copy of the draft, not a published version.
    /// Flow triggers do not start on it.
    /// </summary>
    public bool IsTest { get; set; }

    /// <summary>
    /// The definition a test run executes, copied when it starts so that further edits do not change it. Null for other runs.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public WorkflowDefinition TestDefinition { get; set; }

    /// <summary>
    /// Timestamp when this record was created.
    /// </summary>
    [Required]
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Navigation to the parent workflow.
    /// </summary>
    [ForeignKey(nameof(WorkflowId))]
    public virtual Workflow Workflow { get; set; }

    /// <summary>
    /// Step occurrences belonging to this workflow run.
    /// </summary>
    [CascadeOnDelete]
    public virtual List<JobOccurrence> StepOccurrences { get; set; } = [];

    /// <summary>
    /// States of the steps and nodes of this run.
    /// </summary>
    [CascadeOnDelete]
    public virtual List<WorkflowStepRun> StepRuns { get; set; } = [];

    public static class Projections
    {
        public static Expression<Func<WorkflowRun, WorkflowRun>> List { get; } = r => new WorkflowRun
        {
            Id = r.Id,
            ProjectId = r.ProjectId,
            WorkflowId = r.WorkflowId,
            WorkflowVersion = r.WorkflowVersion,
            CorrelationId = r.CorrelationId,
            Status = r.Status,
            StartTime = r.StartTime,
            ScheduledAt = r.ScheduledAt,
            EndTime = r.EndTime,
            DurationMs = r.DurationMs,
            TriggerReason = r.TriggerReason,
            RerunOfRunId = r.RerunOfRunId,
            ParentRunId = r.ParentRunId,
            IsTest = r.IsTest,
            CreatedAt = r.CreatedAt,
        };
    }
}
