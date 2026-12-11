using Milvasoft.Attributes.Annotations;
using Milvasoft.Core.Utils.Constants;
using System.ComponentModel;
using System.Linq.Expressions;
using System.Text.Json.Serialization;

namespace Milvaion.Application.Dtos.ActivityLogDtos;

/// <summary>
/// Data transfer object for activity log list.
/// </summary>
[Translate]
public class ActivityLogListDto : MilvaionBaseDto<int>
{
    /// <summary>
    /// The username who performed the activity.
    /// </summary>
    public string UserName { get; set; }

    /// <summary>
    /// Activity type.
    /// </summary>
    [DisplayFormat("{activityDescription}")]
    public UserActivity Activity { get; set; }

    /// <summary>
    /// User activity description.
    /// </summary>
    [Filterable(false)]
    [Browsable(false)]
    public string ActivityDescription { get; set; }

    /// <summary>
    /// Date and time of the activity.
    /// </summary>
    [Filterable(FilterComponentType = UiInputConstant.DateTimeInput)]
    public DateTimeOffset ActivityDate { get; set; }

    /// <summary>
    /// Kind of caller.
    /// </summary>
    public AuditActorType? ActorType { get; set; }

    /// <summary>
    /// Address of the caller.
    /// </summary>
    public string IpAddress { get; set; }

    /// <summary>
    /// User agent of the caller.
    /// </summary>
    [Filterable(false)]
    public string UserAgent { get; set; }

    /// <summary>
    /// Kind of the record the activity was about.
    /// </summary>
    public string TargetType { get; set; }

    /// <summary>
    /// Id of the record the activity was about.
    /// </summary>
    public string TargetId { get; set; }

    /// <summary>
    /// Result.
    /// </summary>
    public AuditOutcome? Outcome { get; set; }

    /// <summary>
    /// What was asked (secrets masked) and why it was refused or failed, as JSON.
    /// </summary>
    [Filterable(false)]
    public string Details { get; set; }

    /// <summary>
    /// Trace id of the request.
    /// </summary>
    public string CorrelationId { get; set; }

    /// <summary>
    /// Position in the tamper-evident chain. Null until sealed, a few seconds after the row is written.
    /// </summary>
    public long? ChainIndex { get; set; }

    /// <summary>
    /// Chain hash of the row.
    /// </summary>
    [Filterable(false)]
    public string Hash { get; set; }

    /// <summary>
    /// Projection expression for mapping ActivityLog entity to ActivityLogListDto.
    /// </summary>
    [JsonIgnore]
    [ExcludeFromMetadata]
    public static Expression<Func<ActivityLog, ActivityLogListDto>> Projection { get; } = a => new ActivityLogListDto
    {
        Id = a.Id,
        UserName = a.UserName,
        Activity = a.Activity,
        ActivityDate = a.ActivityDate,
        ActorType = a.ActorType,
        IpAddress = a.IpAddress,
        UserAgent = a.UserAgent,
        TargetType = a.TargetType,
        TargetId = a.TargetId,
        Outcome = a.Outcome,
        Details = a.Details,
        CorrelationId = a.CorrelationId,
        ChainIndex = a.ChainIndex,
        Hash = a.Hash,
    };
}
