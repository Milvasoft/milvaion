using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Milvasoft.Attributes.Annotations;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Dtos.WorkflowDtos;

/// <summary>
/// A trigger of a workflow: a webhook, or an event trigger with its settings and state. A webhook's token is never returned.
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
    /// What starts its runs.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public WorkflowTriggerKind Kind { get; set; }

    /// <summary>
    /// Settings of an event trigger. Secrets appear by name only. Null for a webhook.
    /// </summary>
    public JsonNode Config { get; set; }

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
    /// How many runs it has started (event triggers).
    /// </summary>
    public long FireCount { get; set; }

    /// <summary>
    /// When a polling, mail or file trigger looks next.
    /// </summary>
    public DateTime? NextCheckAt { get; set; }

    /// <summary>
    /// When it last looked.
    /// </summary>
    public DateTime? LastCheckedAt { get; set; }

    /// <summary>
    /// What went wrong the last time; null when the last check went well.
    /// </summary>
    public string LastError { get; set; }

    /// <summary>
    /// When <see cref="LastError"/> happened.
    /// </summary>
    public DateTime? LastErrorAt { get; set; }

    /// <summary>
    /// The last value it fired for, or how far it has read.
    /// </summary>
    public string Watermark { get; set; }

    /// <summary>
    /// Whether an API instance works on it now.
    /// </summary>
    public bool IsActive { get; set; }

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
        Kind = t.Kind,
        Config = ParseConfig(t.Config),
        FireCount = t.FireCount,
        NextCheckAt = t.NextCheckAt,
        LastCheckedAt = t.LastCheckedAt,
        LastError = t.LastError,
        LastErrorAt = t.LastErrorAt,
        Watermark = t.Watermark,
        IsActive = t.LeaseExpiresAt != null && t.LeaseExpiresAt > DateTime.UtcNow,
    };

    /// <summary>
    /// Stored settings as JSON.
    /// </summary>
    public static JsonNode ParseConfig(string config)
    {
        if (string.IsNullOrWhiteSpace(config))
            return null;

        try
        {
            return JsonNode.Parse(config);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>
/// What a test of a trigger saw. Nothing is started, acknowledged, moved or marked by a test.
/// </summary>
[ExcludeFromMetadata]
public class WorkflowTriggerTestDto
{
    /// <summary>
    /// Whether the source could be reached and read.
    /// </summary>
    public bool Success { get; set; }

    /// <summary>
    /// What happened, in words.
    /// </summary>
    public string Message { get; set; }

    /// <summary>
    /// Events it saw (at most a few), each with whether the condition was true and the input a run would get.
    /// </summary>
    public List<WorkflowTriggerTestEventDto> Events { get; set; } = [];
}

/// <summary>
/// An event a test saw.
/// </summary>
[ExcludeFromMetadata]
public class WorkflowTriggerTestEventDto
{
    /// <summary>
    /// The event, as the condition reads it (<c>input</c>).
    /// </summary>
    public JsonNode Event { get; set; }

    /// <summary>
    /// Whether the condition was true.
    /// </summary>
    public bool ConditionMet { get; set; }

    /// <summary>
    /// The input a run would get. Null when the condition was false.
    /// </summary>
    public JsonNode Input { get; set; }

    /// <summary>
    /// Why the condition or the input could not be evaluated.
    /// </summary>
    public string Error { get; set; }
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
