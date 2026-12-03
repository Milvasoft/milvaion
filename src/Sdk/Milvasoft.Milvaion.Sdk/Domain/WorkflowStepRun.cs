using Microsoft.EntityFrameworkCore;
using Milvasoft.Attributes.Annotations;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvasoft.Milvaion.Sdk.Domain;

/// <summary>
/// The state of a step or node of a run, per iteration. A Task step does its work in its occurrence; nodes without a job
/// (Condition, Switch, Merge, Delay) have no occurrence and are recorded here only.
/// </summary>
[Table(SchedulerTableNames.WorkflowStepRuns)]
[DontIndexCreationDate]
[Index(nameof(RunId), nameof(StepId), nameof(Iteration), IsUnique = true)]
[Index(nameof(EventName), nameof(Correlation))]
public class WorkflowStepRun : CreationAuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// The run.
    /// </summary>
    public Guid RunId { get; set; }

    /// <summary>
    /// Id of the step in the run's version of the workflow.
    /// </summary>
    public Guid StepId { get; set; }

    /// <summary>
    /// Key of the step.
    /// </summary>
    [MaxLength(50)]
    public string StepKey { get; set; }

    /// <summary>
    /// Type of the node.
    /// </summary>
    public WorkflowNodeType NodeType { get; set; }

    /// <summary>
    /// Iteration of the step: 0, or the item of a ForEach and the turn of an Agent.
    /// </summary>
    public int Iteration { get; set; }

    /// <summary>
    /// How often the step was run again.
    /// </summary>
    public int Attempt { get; set; }

    /// <summary>
    /// Status.
    /// </summary>
    public WorkflowStepStatus Status { get; set; }

    /// <summary>
    /// Output port it took.
    /// </summary>
    [MaxLength(100)]
    public string Port { get; set; }

    /// <summary>
    /// Input, as JSON.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public string Input { get; set; }

    /// <summary>
    /// Output, as JSON. A Task step's is in its occurrence; a large one is in the payload store (<see cref="PayloadRef"/>).
    /// </summary>
    public string Output { get; set; }

    /// <summary>
    /// Reference of the output in the payload store.
    /// </summary>
    [MaxLength(200)]
    public string PayloadRef { get; set; }

    /// <summary>
    /// Reference of the input in the payload store, when it is too large for <see cref="Input"/>.
    /// </summary>
    [MaxLength(200)]
    public string InputRef { get; set; }

    /// <summary>
    /// Why it failed or was skipped.
    /// </summary>
    public string Error { get; set; }

    /// <summary>
    /// When it started.
    /// </summary>
    public DateTime? StartedAt { get; set; }

    /// <summary>
    /// When it ended.
    /// </summary>
    public DateTime? EndedAt { get; set; }

    /// <summary>
    /// When it continues by itself (Delay, a retry, a timeout).
    /// </summary>
    public DateTime? WakeAt { get; set; }

    /// <summary>
    /// Name of the event a WaitForEvent node waits for, while it waits.
    /// </summary>
    [MaxLength(100)]
    public string EventName { get; set; }

    /// <summary>
    /// Correlation of the event, evaluated when the node started to wait. Null matches any event of the name.
    /// </summary>
    [MaxLength(200)]
    public string Correlation { get; set; }

    /// <summary>
    /// The run a SubWorkflow step, or an item of a ForEach step, started.
    /// </summary>
    public Guid? ChildRunId { get; set; }

    /// <summary>
    /// The occurrence of a Task step.
    /// </summary>
    public Guid? OccurrenceId { get; set; }

    /// <summary>
    /// When the job of the current attempt was handed to the message broker. Null while that is still to be done.
    /// </summary>
    public DateTime? PublishedAt { get; set; }

    /// <summary>
    /// Engine instance that works on this step on its own (an Agent turn), until <see cref="ClaimExpiresAt"/>.
    /// </summary>
    [MaxLength(200)]
    public string ClaimedBy { get; set; }

    /// <summary>
    /// When the claim of <see cref="ClaimedBy"/> ends.
    /// </summary>
    public DateTime? ClaimExpiresAt { get; set; }

    /// <summary>
    /// When it last changed.
    /// </summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>
    /// The run.
    /// </summary>
    [ForeignKey(nameof(RunId))]
    public virtual WorkflowRun Run { get; set; }
}
