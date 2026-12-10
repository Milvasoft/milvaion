namespace CloudJobsWorker.Options;

/// <summary>
/// Configuration of the cloud jobs worker: named cloud connections and the limits every job is held to.
/// </summary>
/// <remarks>
/// A job names a connection (<c>ConnectionName</c>) and may fill or override its fields in the job data (<c>Connection</c>),
/// for example with project secret references such as <c>{{secret:aws-secret-key}}</c>. The API resolves those
/// references at dispatch, so the worker only ever sees the values.
/// </remarks>
public class CloudJobsWorkerOptions
{
    /// <summary>
    /// Configuration section key in appsettings.json.
    /// </summary>
    public const string SectionKey = "CloudJobsWorker";

    /// <summary>
    /// Whether job data may carry connection fields of its own. When false, jobs can only use the connections configured here
    /// and may not name their own Databricks host or function URL. Default: true.
    /// </summary>
    public bool AllowInlineConnections { get; set; } = true;

    /// <summary>
    /// Poll interval for jobs that do not set one, in seconds. Default: 15.
    /// </summary>
    public int DefaultPollIntervalSeconds { get; set; } = 15;

    /// <summary>
    /// Shortest poll interval a job may ask for, in seconds. Default: 2.
    /// </summary>
    public int MinPollIntervalSeconds { get; set; } = 2;

    /// <summary>
    /// Longest a job may wait for a remote run, in minutes, whatever its own TimeoutMinutes says. Default: 1440 (a day).
    /// Keep it below the job consumer's ExecutionTimeoutSeconds so the worker can stop the remote run itself.
    /// </summary>
    public int MaxWaitMinutes { get; set; } = 1440;

    /// <summary>
    /// Largest response or output a job returns, in bytes; longer ones are cut and marked truncated. Default: 1 MiB.
    /// </summary>
    public int MaxResultBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Most Athena rows a job may return, whatever its own MaxRows says. Default: 10000.
    /// </summary>
    public int MaxAthenaRows { get; set; } = 10000;

    /// <summary>Named AWS connections (Lambda, Glue, Athena, ECS).</summary>
    public Dictionary<string, AwsConnection> Aws { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Named Google Cloud connections (Cloud Run jobs).</summary>
    public Dictionary<string, GcpConnection> Gcp { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Named Azure Resource Manager connections (Container Apps jobs).</summary>
    public Dictionary<string, AzureConnection> Azure { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Named Databricks workspaces.</summary>
    public Dictionary<string, DatabricksConnection> Databricks { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Named Azure Function apps.</summary>
    public Dictionary<string, AzureFunctionConnection> AzureFunctions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Problems with the configuration; empty when it is usable. The worker refuses to start otherwise.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();

        if (MinPollIntervalSeconds < 1)
            errors.Add($"{SectionKey}:MinPollIntervalSeconds must be at least 1.");

        if (DefaultPollIntervalSeconds < MinPollIntervalSeconds)
            errors.Add($"{SectionKey}:DefaultPollIntervalSeconds must be at least MinPollIntervalSeconds ({MinPollIntervalSeconds}).");

        if (MaxWaitMinutes < 1)
            errors.Add($"{SectionKey}:MaxWaitMinutes must be at least 1.");

        if (MaxResultBytes < 1)
            errors.Add($"{SectionKey}:MaxResultBytes must be at least 1.");

        if (MaxAthenaRows < 1)
            errors.Add($"{SectionKey}:MaxAthenaRows must be at least 1.");

        Check(errors, nameof(Aws), Aws, c => string.IsNullOrWhiteSpace(c.Region) && string.IsNullOrWhiteSpace(c.ServiceUrl) ? "Region or ServiceUrl is required"
                                           : !string.IsNullOrWhiteSpace(c.AccessKeyId) && string.IsNullOrWhiteSpace(c.SecretAccessKey) ? "SecretAccessKey is required with AccessKeyId" : null);
        Check(errors, nameof(Gcp), Gcp, c => string.IsNullOrWhiteSpace(c.ProjectId) ? "ProjectId is required" : null);
        Check(errors, nameof(Azure), Azure, c => string.IsNullOrWhiteSpace(c.SubscriptionId) ? "SubscriptionId is required"
                                               : !string.IsNullOrWhiteSpace(c.ClientSecret) && (string.IsNullOrWhiteSpace(c.TenantId) || string.IsNullOrWhiteSpace(c.ClientId)) ? "TenantId and ClientId are required with ClientSecret" : null);
        Check(errors, nameof(Databricks), Databricks, c => !IsHttpUrl(c.Host) ? "Host must be an absolute http(s) URL" : null);
        Check(errors, nameof(AzureFunctions), AzureFunctions, c => !IsHttpUrl(c.BaseUrl) ? "BaseUrl must be an absolute http(s) URL" : null);

        return errors;
    }

    private static bool IsHttpUrl(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    private static void Check<T>(List<string> errors, string provider, Dictionary<string, T> connections, Func<T, string> problem) where T : class
    {
        if (connections == null)
            return;

        foreach (var (name, connection) in connections)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                errors.Add($"{SectionKey}:{provider} has a connection without a name.");
                continue;
            }

            if (connection == null)
            {
                errors.Add($"{SectionKey}:{provider}:{name} is empty.");
                continue;
            }

            if (problem(connection) is { } message)
                errors.Add($"{SectionKey}:{provider}:{name}: {message}.");
        }
    }
}

/// <summary>
/// AWS connection. Without keys the default AWS credential chain (environment, profile, instance or task role) is used.
/// </summary>
public class AwsConnection
{
    /// <summary>Region system name, for example eu-west-1.</summary>
    public string Region { get; set; }

    /// <summary>Access key id. Use a secret reference in job data.</summary>
    public string AccessKeyId { get; set; }

    /// <summary>Secret access key. Use a secret reference in job data.</summary>
    public string SecretAccessKey { get; set; }

    /// <summary>Session token of temporary credentials.</summary>
    public string SessionToken { get; set; }

    /// <summary>Endpoint override, for example a LocalStack URL.</summary>
    [ConnectionEndpoint]
    public string ServiceUrl { get; set; }
}

/// <summary>
/// Google Cloud connection. Without a key the application default credentials are used.
/// </summary>
public class GcpConnection
{
    /// <summary>Project id.</summary>
    public string ProjectId { get; set; }

    /// <summary>Default region (location), for example europe-west1.</summary>
    public string Region { get; set; }

    /// <summary>Service account key JSON. Use a secret reference in job data.</summary>
    public string CredentialsJson { get; set; }
}

/// <summary>
/// Azure Resource Manager connection: a service principal, or managed identity when there is no secret.
/// </summary>
public class AzureConnection
{
    /// <summary>Subscription id.</summary>
    public string SubscriptionId { get; set; }

    /// <summary>Entra tenant id.</summary>
    public string TenantId { get; set; }

    /// <summary>Client id of a service principal, or of a user-assigned managed identity when there is no secret.</summary>
    public string ClientId { get; set; }

    /// <summary>Client secret. Use a secret reference in job data.</summary>
    public string ClientSecret { get; set; }

    /// <summary>Resource Manager endpoint. Default: https://management.azure.com (public cloud).</summary>
    [ConnectionEndpoint]
    public string ManagementEndpoint { get; set; }
}

/// <summary>
/// Databricks workspace.
/// </summary>
public class DatabricksConnection
{
    /// <summary>Workspace URL, for example https://adb-123.4.azuredatabricks.net.</summary>
    [ConnectionEndpoint]
    public string Host { get; set; }

    /// <summary>Personal access token or service principal token. Use a secret reference in job data.</summary>
    public string Token { get; set; }
}

/// <summary>
/// Azure Function app.
/// </summary>
public class AzureFunctionConnection
{
    /// <summary>Function app URL, for example https://my-app.azurewebsites.net.</summary>
    [ConnectionEndpoint]
    public string BaseUrl { get; set; }

    /// <summary>Function or host key, sent as x-functions-key. Use a secret reference in job data.</summary>
    public string FunctionKey { get; set; }
}

/// <summary>
/// Marks a connection field that says where the connection points. Job data may not change it on a named connection.
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ConnectionEndpointAttribute : Attribute
{
}
