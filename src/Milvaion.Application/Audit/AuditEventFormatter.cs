using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Audit;

/// <summary>
/// Writes audit events in the formats SIEMs read: CEF, LEEF, JSON, syslog (RFC 5424) frames, Splunk HEC and OTLP/JSON.
/// </summary>
public static class AuditEventFormatter
{
    private const string _vendor = "Milvasoft";
    private const string _product = "Milvaion";

    /// <summary>
    /// ArcSight Common Event Format.
    /// </summary>
    public static string ToCef(AuditEvent e, string productVersion)
    {
        var builder = new StringBuilder(512);

        builder.Append("CEF:0|")
               .Append(CefHeader(_vendor)).Append('|')
               .Append(CefHeader(_product)).Append('|')
               .Append(CefHeader(productVersion ?? "0")).Append('|')
               .Append(CefHeader(e.Activity.ToString())).Append('|')
               .Append(CefHeader(e.ActivityName)).Append('|')
               .Append(e.Severity.ToString(CultureInfo.InvariantCulture)).Append('|');

        var extensions = new List<(string Key, string Value)>
        {
            ("rt", e.Time.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)),
            ("cat", e.Category),
            ("act", e.Activity.ToString()),
            ("outcome", e.Outcome == AuditOutcome.Success ? "success" : "failure"),
            ("suser", e.UserName),
            ("src", IsIp(e.IpAddress) ? e.IpAddress : null),
            ("requestClientApplication", e.UserAgent),
            ("externalId", e.ChainIndex.ToString(CultureInfo.InvariantCulture)),
            ("cs1Label", "projectId"), ("cs1", e.ProjectId?.ToString(CultureInfo.InvariantCulture)),
            ("cs2Label", "targetType"), ("cs2", e.TargetType),
            ("cs3Label", "targetId"), ("cs3", e.TargetId),
            ("cs4Label", "correlationId"), ("cs4", e.CorrelationId),
            ("cs5Label", "actorType"), ("cs5", e.ActorType.ToString()),
            ("cs6Label", "chainHash"), ("cs6", e.Hash),
            ("reason", e.Outcome == AuditOutcome.Success ? null : e.Outcome.ToString()),
            ("msg", Cut(e.Details, 1023))
        };

        // A label without its value says nothing.
        var first = true;

        for (var i = 0; i < extensions.Count; i++)
        {
            var (key, value) = extensions[i];

            if (key.EndsWith("Label", StringComparison.Ordinal))
            {
                if (string.IsNullOrEmpty(extensions[i + 1].Value))
                {
                    i++;
                    continue;
                }
            }

            if (string.IsNullOrEmpty(value))
                continue;

            if (!first)
                builder.Append(' ');

            builder.Append(key).Append('=').Append(CefValue(value));
            first = false;
        }

        return builder.ToString();
    }

    /// <summary>
    /// IBM QRadar Log Event Extended Format 2.0, with '^' between the attributes.
    /// </summary>
    public static string ToLeef(AuditEvent e, string productVersion)
    {
        var builder = new StringBuilder(512);

        builder.Append("LEEF:2.0|")
               .Append(LeefHeader(_vendor)).Append('|')
               .Append(LeefHeader(_product)).Append('|')
               .Append(LeefHeader(productVersion ?? "0")).Append('|')
               .Append(LeefHeader(e.Activity.ToString())).Append("|^|");

        var attributes = new (string Key, string Value)[]
        {
            ("devTime", e.Time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)),
            ("devTimeFormat", "yyyy-MM-dd'T'HH:mm:ss.SSSX"),
            ("cat", e.Category),
            ("sev", e.Severity.ToString(CultureInfo.InvariantCulture)),
            ("outcome", e.Outcome.ToString()),
            ("usrName", e.UserName),
            ("src", IsIp(e.IpAddress) ? e.IpAddress : null),
            ("userAgent", e.UserAgent),
            ("actorType", e.ActorType.ToString()),
            ("projectId", e.ProjectId?.ToString(CultureInfo.InvariantCulture)),
            ("targetType", e.TargetType),
            ("targetId", e.TargetId),
            ("correlationId", e.CorrelationId),
            ("chainIndex", e.ChainIndex.ToString(CultureInfo.InvariantCulture)),
            ("chainHash", e.Hash),
            ("details", Cut(e.Details, 2000))
        };

        builder.AppendJoin('^', attributes.Where(a => !string.IsNullOrEmpty(a.Value)).Select(a => $"{a.Key}={LeefValue(a.Value)}"));

        return builder.ToString();
    }

    /// <summary>
    /// The event as one line of JSON.
    /// </summary>
    public static string ToJsonLine(AuditEvent e) => e.ToJson().ToJsonString();

    /// <summary>
    /// A syslog message (RFC 5424) without the transport framing.
    /// </summary>
    /// <param name="e">The event.</param>
    /// <param name="facility">Syslog facility, 0 to 23. 13 is "log audit".</param>
    /// <param name="hostName">Host name of the sender.</param>
    /// <param name="appName">Application name.</param>
    /// <param name="message">The message body: CEF, LEEF or JSON.</param>
    public static string ToSyslog(AuditEvent e, int facility, string hostName, string appName, string message)
    {
        // Syslog severity: 4 warning for refusals and failures, 5 notice for deletions, 6 informational otherwise.
        var severity = e.Severity >= 5 ? 4 : e.Severity == 4 ? 5 : 6;
        var priority = (Math.Clamp(facility, 0, 23) * 8) + severity;

        return string.Create(CultureInfo.InvariantCulture,
                             $"<{priority}>1 {e.Time.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'} {SyslogToken(hostName, 255)} {SyslogToken(appName, 48)} - {SyslogToken(e.Activity.ToString(), 32)} - {message}");
    }

    /// <summary>
    /// TCP framing of RFC 6587: the length of the message in bytes, a space, the message.
    /// </summary>
    public static byte[] OctetCounted(string message)
    {
        var body = Encoding.UTF8.GetBytes(message);
        var prefix = Encoding.ASCII.GetBytes(body.Length.ToString(CultureInfo.InvariantCulture) + " ");
        var frame = new byte[prefix.Length + body.Length];

        prefix.CopyTo(frame, 0);
        body.CopyTo(frame, prefix.Length);

        return frame;
    }

    /// <summary>
    /// A Splunk HTTP Event Collector envelope.
    /// </summary>
    public static string ToSplunkHec(AuditEvent e, string hostName, string index, string sourceType)
    {
        var envelope = new JsonObject
        {
            ["time"] = Math.Round(e.Time.ToUnixTimeMilliseconds() / 1000.0, 3),
            ["host"] = hostName,
            ["source"] = "milvaion",
            ["sourcetype"] = string.IsNullOrWhiteSpace(sourceType) ? "milvaion:audit" : sourceType,
            ["event"] = e.ToJson()
        };

        if (!string.IsNullOrWhiteSpace(index))
            envelope["index"] = index;

        return envelope.ToJsonString();
    }

    /// <summary>
    /// An OTLP/HTTP JSON logs request (ExportLogsServiceRequest) with one log record per event.
    /// </summary>
    public static string ToOtlp(IEnumerable<AuditEvent> events, string hostName, string productVersion)
    {
        var records = new JsonArray();

        foreach (var e in events)
        {
            var record = new JsonObject
            {
                ["timeUnixNano"] = ((e.Time.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) * 100).ToString(CultureInfo.InvariantCulture),
                ["observedTimeUnixNano"] = ((DateTimeOffset.UtcNow.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) * 100).ToString(CultureInfo.InvariantCulture),
                ["severityNumber"] = e.Severity >= 5 ? 13 : 9,
                ["severityText"] = e.Severity >= 5 ? "WARN" : "INFO",
                ["body"] = new JsonObject { ["stringValue"] = $"{e.UserName} {e.ActivityName.ToLowerInvariant()}: {e.Outcome.ToString().ToLowerInvariant()}" },
                ["attributes"] = Attributes(
                    ("event.name", $"milvaion.audit.{e.Activity}"),
                    ("milvaion.audit.id", e.Id.ToString(CultureInfo.InvariantCulture)),
                    ("milvaion.audit.chain_index", e.ChainIndex.ToString(CultureInfo.InvariantCulture)),
                    ("milvaion.audit.chain_hash", e.Hash),
                    ("milvaion.audit.category", e.Category),
                    ("milvaion.audit.activity", e.Activity.ToString()),
                    ("milvaion.audit.outcome", e.Outcome.ToString()),
                    ("milvaion.audit.actor_type", e.ActorType.ToString()),
                    ("milvaion.audit.target_type", e.TargetType),
                    ("milvaion.audit.target_id", e.TargetId),
                    ("milvaion.audit.details", e.Details),
                    ("milvaion.project.id", e.ProjectId?.ToString(CultureInfo.InvariantCulture)),
                    ("user.name", e.UserName),
                    ("client.address", e.IpAddress),
                    ("user_agent.original", e.UserAgent))
            };

            if (IsTraceId(e.CorrelationId))
                record["traceId"] = e.CorrelationId;

            records.Add(record);
        }

        var request = new JsonObject
        {
            ["resourceLogs"] = new JsonArray
            {
                new JsonObject
                {
                    ["resource"] = new JsonObject
                    {
                        ["attributes"] = Attributes(("service.name", "milvaion"), ("service.version", productVersion), ("host.name", hostName))
                    },
                    ["scopeLogs"] = new JsonArray
                    {
                        new JsonObject
                        {
                            ["scope"] = new JsonObject { ["name"] = "Milvaion.Audit", ["version"] = productVersion },
                            ["logRecords"] = records
                        }
                    }
                }
            }
        };

        return request.ToJsonString();
    }

    private static JsonArray Attributes(params (string Key, string Value)[] attributes)
    {
        var array = new JsonArray();

        foreach (var (key, value) in attributes)
            if (!string.IsNullOrEmpty(value))
                array.Add(new JsonObject { ["key"] = key, ["value"] = new JsonObject { ["stringValue"] = value } });

        return array;
    }

    private static bool IsIp(string value) => !string.IsNullOrEmpty(value) && IPAddress.TryParse(value, out _);

    private static bool IsTraceId(string value) => value is { Length: 32 } && value.All(Uri.IsHexDigit) && value.Any(c => c != '0');

    private static string Cut(string value, int max) => string.IsNullOrEmpty(value) || value.Length <= max ? value : value[..max];

    private static string CefHeader(string value) => NoNewLines(value).Replace("\\", "\\\\").Replace("|", "\\|");

    private static string CefValue(string value) => value.Replace("\\", "\\\\").Replace("=", "\\=").Replace("\r", "\\r").Replace("\n", "\\n");

    private static string LeefHeader(string value) => NoNewLines(value).Replace("|", "\\|");

    private static string LeefValue(string value) => NoNewLines(value).Replace('^', ' ').Replace('\t', ' ');

    private static string NoNewLines(string value) => value.Replace("\r", " ").Replace("\n", " ");

    // Header fields of RFC 5424: printable US-ASCII without spaces, "-" when empty.
    private static string SyslogToken(string value, int max)
    {
        if (string.IsNullOrEmpty(value))
            return "-";

        var token = new string([.. value.Where(c => c is > ' ' and < (char)127)]);

        if (token.Length == 0)
            return "-";

        return token.Length <= max ? token : token[..max];
    }
}
