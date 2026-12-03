using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvasoft.Milvaion.Sdk.Domain;

/// <summary>
/// A use of an approval link or of an answer in Milvaion. A token is used once.
/// </summary>
[Table(SchedulerTableNames.WorkflowApprovalTokens)]
public class WorkflowApprovalToken
{
    /// <summary>
    /// The token.
    /// </summary>
    [Key]
    public Guid TokenId { get; set; }

    /// <summary>
    /// The approval: the step run of the Approval node.
    /// </summary>
    public Guid ApprovalId { get; set; }

    /// <summary>
    /// When it was used.
    /// </summary>
    public DateTime UsedAt { get; set; }
}
