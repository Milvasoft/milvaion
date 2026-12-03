using System.Linq.Expressions;
using System.Text.Json.Serialization;
using Milvasoft.Attributes.Annotations;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Dtos.WorkflowDtos;

/// <summary>
/// A webhook trigger. The token is never returned.
/// </summary>
[ExcludeFromMetadata]
public class WorkflowTriggerDto : MilvaionBaseDto<Guid>
{
    /// <summary>
    /// The workflow it triggers.
    /// </summary>
    public Guid WorkflowId { get; set; }

    /// <summary>
    /// Name.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// A disabled trigger answers like one that does not exist.
    /// </summary>
    public bool IsEnabled { get; set; }

    /// <summary>
    /// Secret of the project requests are signed with. Null when they are not signed.
    /// </summary>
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

    /// <summary>
    /// Projection.
    /// </summary>
    [JsonIgnore]
    [ExcludeFromMetadata]
    public static Expression<Func<WorkflowTrigger, WorkflowTriggerDto>> Projection { get; } = t => new WorkflowTriggerDto
    {
        Id = t.Id,
        WorkflowId = t.WorkflowId,
        Name = t.Name,
        IsEnabled = t.IsEnabled,
        SecretName = t.SecretName,
        ResponseTimeoutSeconds = t.ResponseTimeoutSeconds,
        RateLimitPerMinute = t.RateLimitPerMinute,
        LastTriggeredAt = t.LastTriggeredAt,
    };
}

/// <summary>
/// A new token. It cannot be read again.
/// </summary>
[ExcludeFromMetadata]
public class WorkflowTriggerTokenDto : MilvaionBaseDto<Guid>
{
    /// <summary>
    /// The token.
    /// </summary>
    [LogMasked]
    public string Token { get; set; }

    /// <summary>
    /// Path to post to.
    /// </summary>
    public string Path { get; set; }
}
