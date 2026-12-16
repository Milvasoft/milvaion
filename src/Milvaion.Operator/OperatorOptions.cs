namespace Milvaion.Operator;

/// <summary>
/// Settings of the operator, from the <c>Operator</c> section (environment: <c>Operator__MilvaionUrl</c>, ...).
/// </summary>
public sealed class OperatorOptions
{
    /// <summary>Configuration section.</summary>
    public const string Section = "Operator";

    /// <summary>Address of the Milvaion API, e.g. http://milvaion-api.milvaion.svc. Include the base path if there is one.</summary>
    public string MilvaionUrl { get; set; }

    /// <summary>API key the operator applies resources with.</summary>
    public string ApiKey { get; set; }

    /// <summary>Project the API key must belong to (X-Milvaion-Project). Empty: the key's own project.</summary>
    public string Project { get; set; }

    /// <summary>Namespaces to watch. Empty: every namespace (needs a ClusterRole).</summary>
    public List<string> WatchNamespaces { get; set; } = [];

    /// <summary>Path of the milvaion CLI that applies jobs and workflows.</summary>
    public string CliPath { get; set; } = "milvaion";

    /// <summary>How often every resource is listed again, in seconds. Retries and re-applies are checked then too.</summary>
    public int ResyncSeconds { get; set; } = 60;

    /// <summary>A resource that did not change is applied again after this many minutes, undoing edits made in the dashboard.</summary>
    public int ReapplyMinutes { get; set; } = 10;

    /// <summary>Longest a single CLI run may take, in seconds.</summary>
    public int CommandTimeoutSeconds { get; set; } = 300;

    /// <summary>File refreshed while the controller loop runs, for the liveness probe. Empty: none.</summary>
    public string LiveFile { get; set; } = "/tmp/live";
}
