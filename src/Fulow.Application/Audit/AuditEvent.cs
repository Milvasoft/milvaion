using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fulow.Application.Audit;

/// <summary>
/// A sealed audit row as it is sent to a SIEM.
/// </summary>
public sealed record AuditEvent
{
    /// <summary>Id of the row.</summary>
    public int Id { get; init; }

    /// <summary>Position in the tamper-evident chain.</summary>
    public long ChainIndex { get; init; }

    /// <summary>When it happened.</summary>
    public DateTimeOffset Time { get; init; }

    /// <summary>The activity.</summary>
    public UserActivity Activity { get; init; }

    /// <summary>Caller name.</summary>
    public string UserName { get; init; }

    /// <summary>Kind of caller.</summary>
    public AuditActorType ActorType { get; init; }

    /// <summary>Caller address.</summary>
    public string IpAddress { get; init; }

    /// <summary>Caller user agent.</summary>
    public string UserAgent { get; init; }

    /// <summary>Kind of record.</summary>
    public string TargetType { get; init; }

    /// <summary>Id of the record.</summary>
    public string TargetId { get; init; }

    /// <summary>Result.</summary>
    public AuditOutcome Outcome { get; init; }

    /// <summary>Project, null for none.</summary>
    public int? ProjectId { get; init; }

    /// <summary>Trace id of the request.</summary>
    public string CorrelationId { get; init; }

    /// <summary>Details JSON.</summary>
    public string Details { get; init; }

    /// <summary>Chain hash.</summary>
    public string Hash { get; init; }

    /// <summary>
    /// Authentication, Authorization or Configuration.
    /// </summary>
    public string Category => Activity switch
    {
        UserActivity.Login or UserActivity.LoginFailed or UserActivity.ApiKeyRejected
            or UserActivity.EnableTwoFactor or UserActivity.DisableTwoFactor or UserActivity.RenewRecoveryCodes or UserActivity.ResetTwoFactor => "Authentication",
        UserActivity.AccessDenied => "Authorization",
        _ => "Configuration"
    };

    /// <summary>
    /// Severity from 0 to 10 (CEF): refusals and failed logins are the ones a SOC looks at.
    /// </summary>
    public int Severity => (Activity, Outcome) switch
    {
        (UserActivity.AccessDenied or UserActivity.ApiKeyRejected, _) => 7,
        (UserActivity.LoginFailed, _) => 6,
        (_, AuditOutcome.Denied) => 7,
        (_, AuditOutcome.Failed) => 5,
        _ when Activity.ToString().StartsWith("Delete", StringComparison.Ordinal) => 4,
        _ => 3
    };

    /// <summary>
    /// The activity in words: "CreateScheduledJob" becomes "Create scheduled job".
    /// </summary>
    public string ActivityName
    {
        get
        {
            var name = Activity.ToString();
            var builder = new System.Text.StringBuilder(name.Length + 8);

            for (var i = 0; i < name.Length; i++)
            {
                if (i > 0 && char.IsUpper(name[i]))
                    builder.Append(' ').Append(char.ToLowerInvariant(name[i]));
                else
                    builder.Append(name[i]);
            }

            return builder.ToString();
        }
    }

    /// <summary>
    /// The event for a sealed row.
    /// </summary>
    public static AuditEvent From(ActivityLog log) => new()
    {
        Id = log.Id,
        ChainIndex = log.ChainIndex ?? 0,
        Time = log.ActivityDate,
        Activity = log.Activity,
        UserName = log.UserName,
        ActorType = log.ActorType ?? AuditActorType.User,
        IpAddress = log.IpAddress,
        UserAgent = log.UserAgent,
        TargetType = log.TargetType,
        TargetId = log.TargetId,
        Outcome = log.Outcome ?? AuditOutcome.Success,
        ProjectId = log.ProjectId,
        CorrelationId = log.CorrelationId,
        Details = log.Details,
        Hash = log.Hash
    };

    /// <summary>
    /// The event as a JSON object, the details embedded as JSON.
    /// </summary>
    public JsonObject ToJson()
    {
        var json = new JsonObject
        {
            ["id"] = Id,
            ["chainIndex"] = ChainIndex,
            ["time"] = Time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'", System.Globalization.CultureInfo.InvariantCulture),
            ["vendor"] = "Milvasoft",
            ["product"] = "Fulow",
            ["category"] = Category,
            ["activity"] = Activity.ToString(),
            ["activityName"] = ActivityName,
            ["severity"] = Severity,
            ["outcome"] = Outcome.ToString(),
            ["userName"] = UserName,
            ["actorType"] = ActorType.ToString(),
            ["ipAddress"] = IpAddress,
            ["userAgent"] = UserAgent,
            ["targetType"] = TargetType,
            ["targetId"] = TargetId,
            ["projectId"] = ProjectId,
            ["correlationId"] = CorrelationId,
            ["hash"] = Hash
        };

        if (!string.IsNullOrEmpty(Details))
        {
            try
            {
                json["details"] = JsonNode.Parse(Details);
            }
            catch (JsonException)
            {
                json["details"] = Details;
            }
        }

        return json;
    }
}
