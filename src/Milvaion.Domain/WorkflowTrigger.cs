using Microsoft.EntityFrameworkCore;
using Milvaion.Domain.Enums;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// Something that starts runs of a workflow: a webhook (<c>POST /hooks/{token}</c>), or an event trigger of another
/// <see cref="Kind"/> whose settings are in <see cref="Config"/>.
/// </summary>
/// <remarks>
/// Only the hash of a webhook's token is kept; the token itself is shown once, when it is made. The state columns
/// (<see cref="NextCheckAt"/> and after) belong to the event trigger service and are written with plain updates, so
/// they do not change the audit columns.
/// </remarks>
[Table(TableNames.WorkflowTriggers)]
[Index(nameof(TokenHash), IsUnique = true)]
[Index(nameof(Kind), nameof(SourceId))]
[Index(nameof(Kind), nameof(NextCheckAt))]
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
    /// What starts its runs.
    /// </summary>
    public WorkflowTriggerKind Kind { get; set; } = WorkflowTriggerKind.Webhook;

    /// <summary>
    /// Settings of an event trigger, as JSON. Null for a webhook.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public string Config { get; set; }

    /// <summary>
    /// The job or workflow a flow trigger watches. Null for other kinds.
    /// </summary>
    public Guid? SourceId { get; set; }

    /// <summary>
    /// SHA-256 of the token, in hex. Null for kinds other than a webhook.
    /// </summary>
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
    /// Requests accepted per minute, by each API instance, for a webhook. Runs started per minute for other kinds.
    /// </summary>
    public int RateLimitPerMinute { get; set; }

    /// <summary>
    /// When it last triggered a run.
    /// </summary>
    public DateTime? LastTriggeredAt { get; set; }

    /// <summary>
    /// When a polling, mail or file trigger looks next. Null: as soon as possible.
    /// </summary>
    public DateTime? NextCheckAt { get; set; }

    /// <summary>
    /// When it last looked (or a queue trigger last received).
    /// </summary>
    public DateTime? LastCheckedAt { get; set; }

    /// <summary>
    /// What went wrong the last time, or null when the last check went well.
    /// </summary>
    [MaxLength(2000)]
    public string LastError { get; set; }

    /// <summary>
    /// When <see cref="LastError"/> happened.
    /// </summary>
    public DateTime? LastErrorAt { get; set; }

    /// <summary>
    /// The last value a polling trigger fired for, or how far a mail trigger has read.
    /// </summary>
    [MaxLength(2000)]
    public string Watermark { get; set; }

    /// <summary>
    /// Other state of the kind, as JSON: for example the job occurrence a polling trigger waits for.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public string RuntimeState { get; set; }

    /// <summary>
    /// How many runs it has started.
    /// </summary>
    public long FireCount { get; set; }

    /// <summary>
    /// The API instance that works on it now, for kinds the event trigger service runs.
    /// </summary>
    [MaxLength(200)]
    public string LeasedBy { get; set; }

    /// <summary>
    /// Until when <see cref="LeasedBy"/> holds it. Another instance takes it over after that.
    /// </summary>
    public DateTime? LeaseExpiresAt { get; set; }
}

/// <summary>
/// An event an event trigger handled, so that it is handled once: a file, a mail, a message, the end of a run. Kept for
/// a while after it was last seen. Every run an event trigger starts has one, which is also how runs are counted for
/// the rate limit.
/// </summary>
[Table(TableNames.WorkflowTriggerFirings)]
[PrimaryKey(nameof(TriggerId), nameof(Key))]
[Index(nameof(TriggerId), nameof(FiredAt))]
public class WorkflowTriggerFiring
{
    /// <summary>
    /// The trigger.
    /// </summary>
    public Guid TriggerId { get; set; }

    /// <summary>
    /// What makes the event the same event: for example a hash of a file's path, size and time.
    /// </summary>
    [MaxLength(200)]
    public string Key { get; set; }

    /// <summary>
    /// When it fired (UTC).
    /// </summary>
    public DateTime FiredAt { get; set; }

    /// <summary>
    /// When the event was last seen (UTC), for example a file that is still there.
    /// </summary>
    public DateTime SeenAt { get; set; }

    /// <summary>
    /// The run it started. Null when no run was started for it (it was filtered out).
    /// </summary>
    public Guid? RunId { get; set; }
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
