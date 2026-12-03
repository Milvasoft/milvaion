using Microsoft.EntityFrameworkCore;
using Milvasoft.Core.EntityBases.Concrete;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvasoft.Milvaion.Sdk.Domain;

/// <summary>
/// A decision about a tool call of an Agent node that waited for an approval. One per call.
/// </summary>
[Table(SchedulerTableNames.WorkflowAgentDecisions)]
[Index(nameof(StepRunId), nameof(Index), IsUnique = true)]
public class WorkflowAgentDecision : BaseEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// The step run of the Agent node (iteration 0).
    /// </summary>
    public Guid StepRunId { get; set; }

    /// <summary>
    /// Index of the call's iteration.
    /// </summary>
    public int Index { get; set; }

    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// Hash of the call that was decided on; a different call is not decided by it.
    /// </summary>
    [MaxLength(64)]
    public string Hash { get; set; }

    /// <summary>
    /// Whether the call may run.
    /// </summary>
    public bool Approve { get; set; }

    /// <summary>
    /// Who decided.
    /// </summary>
    [MaxLength(200)]
    public string DecidedBy { get; set; }

    /// <summary>
    /// When.
    /// </summary>
    public DateTime DecidedAt { get; set; }
}
