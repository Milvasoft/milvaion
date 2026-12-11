namespace Milvaion.Application.Audit;

/// <summary>
/// Settings of an audit forwarder. Only the fields of its type are kept; the secret is stored encrypted and never returned.
/// </summary>
public sealed class AuditForwarderSettings
{
    // Syslog

    /// <summary>Syslog host name or address.</summary>
    public string Host { get; set; }

    /// <summary>Syslog port: 514 for UDP and TCP, 6514 for TLS.</summary>
    public int? Port { get; set; }

    /// <summary>Syslog transport.</summary>
    public SyslogProtocol Protocol { get; set; } = SyslogProtocol.Tls;

    /// <summary>Syslog message format.</summary>
    public SyslogFormat Format { get; set; } = SyslogFormat.Cef;

    /// <summary>Syslog facility, 0 to 23. 13 is "log audit".</summary>
    public int Facility { get; set; } = 13;

    /// <summary>APP-NAME of the syslog messages.</summary>
    public string AppName { get; set; } = "milvaion";

    // HTTP and OTLP

    /// <summary>Address the events are posted to. For OTLP the collector's base address; /v1/logs is added unless given.</summary>
    public string Url { get; set; }

    /// <summary>Body format of an HTTP forwarder.</summary>
    public HttpAuditFormat HttpFormat { get; set; } = HttpAuditFormat.JsonArray;

    /// <summary>Name of the header that carries the credential, such as "Authorization" or "DD-API-KEY".</summary>
    public string AuthHeaderName { get; set; }

    /// <summary>Value of that header, such as "Splunk &lt;token&gt;". Secret: written, never returned.</summary>
    public string AuthHeaderValue { get; set; }

    /// <summary>Splunk index. Empty for the token's default.</summary>
    public string SplunkIndex { get; set; }

    /// <summary>Splunk source type. Empty for "milvaion:audit".</summary>
    public string SplunkSourceType { get; set; }

    // Filter

    /// <summary>Outcomes to forward. Empty for all.</summary>
    public List<AuditOutcome> Outcomes { get; set; } = [];

    /// <summary>Activities not to forward.</summary>
    public List<UserActivity> ExcludedActivities { get; set; } = [];

    /// <summary>
    /// True when the event passes the filter.
    /// </summary>
    public bool Accepts(AuditEvent e)
        => (Outcomes is not { Count: > 0 } || Outcomes.Contains(e.Outcome)) && (ExcludedActivities is not { Count: > 0 } || !ExcludedActivities.Contains(e.Activity));
}
