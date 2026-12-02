using Microsoft.EntityFrameworkCore;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// A webhook that triggers a workflow: <c>POST /hooks/{token}</c>.
/// </summary>
/// <remarks>
/// Only the hash of the token is kept; the token itself is shown once, when it is made.
/// </remarks>
[Table(TableNames.WorkflowTriggers)]
[Index(nameof(TokenHash), IsUnique = true)]
public class WorkflowTrigger : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// The workflow it triggers.
    /// </summary>
    public Guid WorkflowId { get; set; }

    /// <summary>
    /// Name.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>
    /// A disabled trigger answers like one that does not exist.
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// SHA-256 of the token, in hex.
    /// </summary>
    [Required]
    [MaxLength(64)]
    public string TokenHash { get; set; }

    /// <summary>
    /// Secret of the project requests are signed with. Null when they are not signed.
    /// </summary>
    [MaxLength(100)]
    public string SecretName { get; set; }

    /// <summary>
    /// How long a request waits for the run to finish, in seconds. Null answers right away.
    /// </summary>
    public int? ResponseTimeoutSeconds { get; set; }

    /// <summary>
    /// Requests accepted per minute, by each API instance.
    /// </summary>
    public int RateLimitPerMinute { get; set; }

    /// <summary>
    /// When it last triggered a run.
    /// </summary>
    public DateTime? LastTriggeredAt { get; set; }
}

/// <summary>
/// A signed request that was accepted, so that it is accepted only once. Kept as long as its timestamp is valid.
/// </summary>
[Table(TableNames.WorkflowTriggerReceipts)]
[PrimaryKey(nameof(TriggerId), nameof(SignatureHash))]
public class WorkflowTriggerReceipt
{
    /// <summary>
    /// The trigger.
    /// </summary>
    public Guid TriggerId { get; set; }

    /// <summary>
    /// SHA-256 of the signature, in hex.
    /// </summary>
    [MaxLength(64)]
    public string SignatureHash { get; set; }

    /// <summary>
    /// When it was received (UTC).
    /// </summary>
    public DateTime ReceivedAt { get; set; }
}
