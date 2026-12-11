using Microsoft.EntityFrameworkCore;
using Milvaion.Domain.Enums;
using Milvasoft.Core.EntityBases.Concrete;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// Entity of the ActivityLogs table.
/// </summary>
[Table(TableNames.ActivityLogs)]
[Index(nameof(ActivityDate), IsDescending = [true])]
public class ActivityLog : BaseEntity<int>, IOptionalProjectScoped
{
    /// <summary>
    /// Id of the owning project. Null for activity outside any project. See <see cref="IOptionalProjectScoped"/>.
    /// </summary>
    public int? ProjectId { get; set; }

    /// <summary>
    /// Username of the user performing the activity.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string UserName { get; set; }

    /// <summary>
    /// Description of the activity performed.
    /// </summary>
    [Required]
    public UserActivity Activity { get; set; }

    /// <summary>
    /// Date and time when the activity occurred.
    /// </summary>
    [Required]
    [MaxLength(255)]
    public DateTimeOffset ActivityDate { get; set; }

    /// <summary>
    /// What kind of caller performed the activity. Null for rows written before 2.5.
    /// </summary>
    public AuditActorType? ActorType { get; set; }

    /// <summary>
    /// Address of the caller, after the trusted forwarded headers are applied.
    /// </summary>
    [MaxLength(64)]
    public string IpAddress { get; set; }

    /// <summary>
    /// User agent of the caller, cut to 256 characters.
    /// </summary>
    [MaxLength(256)]
    public string UserAgent { get; set; }

    /// <summary>
    /// Kind of the record the activity was about, such as "ScheduledJob".
    /// </summary>
    [MaxLength(64)]
    public string TargetType { get; set; }

    /// <summary>
    /// Id of the record the activity was about.
    /// </summary>
    [MaxLength(128)]
    public string TargetId { get; set; }

    /// <summary>
    /// Whether the activity succeeded, was refused or failed. Null for rows written before 2.5.
    /// </summary>
    public AuditOutcome? Outcome { get; set; }

    /// <summary>
    /// JSON with what was asked (secrets masked), and the reason of a refusal or failure. At most 8 KB.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public string Details { get; set; }

    /// <summary>
    /// Trace id of the request, to join the row with the logs and traces of the same request.
    /// </summary>
    [MaxLength(64)]
    public string CorrelationId { get; set; }

    /// <summary>
    /// Position of the row in the tamper-evident chain. Set once by the chain sealer; null until then.
    /// </summary>
    public long? ChainIndex { get; set; }

    /// <summary>
    /// Hash of the row before this one in the chain. Null for the first row of the chain.
    /// </summary>
    [MaxLength(64)]
    public string PreviousHash { get; set; }

    /// <summary>
    /// SHA-256 of <see cref="PreviousHash"/> and the row's content, hex encoded. Null until the row is sealed.
    /// </summary>
    [MaxLength(64)]
    public string Hash { get; set; }
}
