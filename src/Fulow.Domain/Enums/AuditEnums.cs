namespace Fulow.Domain.Enums;

/// <summary>
/// What kind of caller performed an audited activity.
/// </summary>
public enum AuditActorType : byte
{
    /// <summary>A signed-in user of the panel or the REST API.</summary>
    User = 0,

    /// <summary>A caller that authenticated with an API key.</summary>
    ApiKey = 1,

    /// <summary>An MCP client, through the /mcp endpoint.</summary>
    Mcp = 2,

    /// <summary>The built-in AI assistant, acting for the signed-in user.</summary>
    Assistant = 3,

    /// <summary>Fulow itself: background services, scheduled work.</summary>
    System = 4,

    /// <summary>An unauthenticated caller, such as a failed login.</summary>
    Anonymous = 5,

    /// <summary>The background agent, on its own (proposals are applied by a user).</summary>
    Agent = 6
}

/// <summary>
/// Result of an audited activity.
/// </summary>
public enum AuditOutcome : byte
{
    /// <summary>The activity was carried out.</summary>
    Success = 0,

    /// <summary>The caller was not allowed to do it.</summary>
    Denied = 1,

    /// <summary>It was allowed but did not succeed (validation, not found, conflict, error).</summary>
    Failed = 2
}

/// <summary>
/// How an audit forwarder delivers the audit log to a SIEM.
/// </summary>
public enum AuditForwarderType : byte
{
    /// <summary>Syslog (RFC 5424) over UDP, TCP or TLS, with CEF, LEEF or JSON messages. QRadar, ArcSight, Sentinel, syslog-ng, rsyslog.</summary>
    Syslog = 0,

    /// <summary>HTTP POST of JSON batches. Splunk HEC, Elastic, Datadog, Logstash, any collector with an HTTP input.</summary>
    Http = 1,

    /// <summary>OpenTelemetry logs over OTLP/HTTP (JSON). OpenTelemetry Collector, Grafana, most observability backends.</summary>
    Otlp = 2
}

/// <summary>
/// Transport of a syslog forwarder.
/// </summary>
public enum SyslogProtocol : byte
{
    /// <summary>UDP datagrams, one message each. Messages can be lost.</summary>
    Udp = 0,

    /// <summary>TCP with octet-counting framing (RFC 6587).</summary>
    Tcp = 1,

    /// <summary>TCP over TLS (RFC 5425).</summary>
    Tls = 2
}

/// <summary>
/// Message format of a syslog forwarder.
/// </summary>
public enum SyslogFormat : byte
{
    /// <summary>ArcSight Common Event Format.</summary>
    Cef = 0,

    /// <summary>IBM QRadar Log Event Extended Format 2.0.</summary>
    Leef = 1,

    /// <summary>One JSON object per message.</summary>
    Json = 2
}

/// <summary>
/// Body format of an HTTP forwarder.
/// </summary>
public enum HttpAuditFormat : byte
{
    /// <summary>A JSON array of events.</summary>
    JsonArray = 0,

    /// <summary>One JSON object per line (NDJSON).</summary>
    JsonLines = 1,

    /// <summary>Splunk HTTP Event Collector envelopes, one per line.</summary>
    SplunkHec = 2
}
