using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using StorageWorker.Jobs;
using StorageWorker.Options;

namespace StorageWorker.Services;

/// <summary>
/// A connection ready for a job: the configuration with the job's credentials applied, and the bucket to use.
/// </summary>
/// <param name="Name">Connection alias.</param>
/// <param name="Config">Effective configuration. A copy: changing it does not change the worker's options.</param>
/// <param name="Bucket">Bucket or container.</param>
/// <param name="UsesJobCredentials">Whether the job's credentials replaced the configured ones.</param>
public sealed record ResolvedStorageConnection(string Name, StorageConnectionConfig Config, string Bucket, bool UsesJobCredentials)
{
    /// <summary>
    /// Refuses writes on a read-only connection.
    /// </summary>
    public void EnsureWritable(string operation)
    {
        if (Config.ReadOnly)
            throw new PermanentJobException($"Connection '{Name}' is read-only; {operation} is not allowed.");
    }
}

/// <summary>
/// Turns a connection alias, a bucket and optional job credentials into a <see cref="ResolvedStorageConnection"/>.
/// </summary>
public static class StorageConnectionResolver
{
    /// <summary>
    /// Resolves the connection or throws a <see cref="PermanentJobException"/> explaining why it cannot be used.
    /// </summary>
    public static ResolvedStorageConnection Resolve(StorageWorkerOptions options, string connectionName, string bucket, StorageCredentials credentials)
    {
        if (string.IsNullOrWhiteSpace(connectionName))
            throw new PermanentJobException($"Connection is required. Available: {string.Join(", ", options.Connections.Keys)}");

        if (!options.Connections.TryGetValue(connectionName.Trim(), out var configured) || configured == null)
            throw new PermanentJobException($"Storage connection '{connectionName}' not found. Available: {string.Join(", ", options.Connections.Keys)}");

        var config = Copy(configured);
        var usesJobCredentials = HasAny(credentials);

        if (usesJobCredentials)
        {
            if (!configured.AllowJobCredentials)
                throw new PermanentJobException($"Connection '{connectionName}' does not accept credentials from job data (AllowJobCredentials is false).");

            Apply(config, credentials);
        }

        var effectiveBucket = StorageKeys.NormalizeBucket(string.IsNullOrWhiteSpace(bucket) ? config.DefaultBucket : bucket);

        if (config.AllowedBuckets?.Count > 0 && !config.AllowedBuckets.Contains(effectiveBucket, StringComparer.Ordinal))
            throw new PermanentJobException($"Bucket '{effectiveBucket}' is not allowed on connection '{connectionName}'.");

        Validate(connectionName, config);

        return new ResolvedStorageConnection(connectionName.Trim(), config, effectiveBucket, usesJobCredentials);
    }

    /// <summary>
    /// Whether any credential field is set.
    /// </summary>
    public static bool HasAny(StorageCredentials credentials)
        => credentials != null && new[]
        {
            credentials.AccessKey, credentials.SecretKey, credentials.SessionToken, credentials.ConnectionString,
            credentials.AccountKey, credentials.SasToken, credentials.ServiceAccountJson
        }.Any(v => !string.IsNullOrWhiteSpace(v));

    /// <summary>
    /// Writes the job's credentials over the configured ones. Set fields of the provider replace the configured
    /// credential set as a whole, so a job key is never paired with a configured secret.
    /// </summary>
    internal static void Apply(StorageConnectionConfig config, StorageCredentials credentials)
    {
        switch (config.Provider)
        {
            case StorageProviderType.S3:
                config.AccessKey = Clean(credentials.AccessKey);
                config.SecretKey = Clean(credentials.SecretKey);
                config.SessionToken = Clean(credentials.SessionToken);
                break;

            case StorageProviderType.AzureBlob:
                config.ConnectionString = Clean(credentials.ConnectionString);
                config.AccountKey = Clean(credentials.AccountKey);
                config.SasToken = Clean(credentials.SasToken);
                break;

            case StorageProviderType.GoogleCloudStorage:
                config.ServiceAccountJson = Clean(credentials.ServiceAccountJson);
                config.ServiceAccountFile = null;
                break;
        }
    }

    /// <summary>
    /// Checks that the provider has what it needs.
    /// </summary>
    internal static void Validate(string name, StorageConnectionConfig config)
    {
        switch (config.Provider)
        {
            case StorageProviderType.S3:
                if (string.IsNullOrWhiteSpace(config.AccessKey) != string.IsNullOrWhiteSpace(config.SecretKey))
                    throw new PermanentJobException($"Connection '{name}': S3 needs both AccessKey and SecretKey, or neither for the default AWS credential chain.");

                if (!string.IsNullOrWhiteSpace(config.Endpoint) && !IsHttpUrl(config.Endpoint))
                    throw new PermanentJobException($"Connection '{name}': Endpoint must be an http or https URL.");
                break;

            case StorageProviderType.AzureBlob:
                if (string.IsNullOrWhiteSpace(config.ConnectionString))
                {
                    if (!IsHttpUrl(config.AccountUrl))
                        throw new PermanentJobException($"Connection '{name}': Azure needs a ConnectionString, or an AccountUrl with AccountName and AccountKey or a SasToken.");

                    var sharedKey = !string.IsNullOrWhiteSpace(config.AccountName) && !string.IsNullOrWhiteSpace(config.AccountKey);

                    if (!sharedKey && string.IsNullOrWhiteSpace(config.SasToken))
                        throw new PermanentJobException($"Connection '{name}': Azure AccountUrl needs AccountName and AccountKey, or a SasToken.");
                }
                break;

            case StorageProviderType.GoogleCloudStorage:
                if (!string.IsNullOrWhiteSpace(config.Endpoint) && !IsHttpUrl(config.Endpoint))
                    throw new PermanentJobException($"Connection '{name}': Endpoint must be an http or https URL.");
                break;

            default:
                throw new PermanentJobException($"Connection '{name}': provider '{config.Provider}' is not supported.");
        }
    }

    private static bool IsHttpUrl(string value)
        => Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static string Clean(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static StorageConnectionConfig Copy(StorageConnectionConfig c) => new()
    {
        Provider = c.Provider,
        Endpoint = c.Endpoint,
        Region = c.Region,
        ForcePathStyle = c.ForcePathStyle,
        AccessKey = c.AccessKey,
        SecretKey = c.SecretKey,
        SessionToken = c.SessionToken,
        ConnectionString = c.ConnectionString,
        AccountUrl = c.AccountUrl,
        AccountName = c.AccountName,
        AccountKey = c.AccountKey,
        SasToken = c.SasToken,
        ServiceAccountJson = c.ServiceAccountJson,
        ServiceAccountFile = c.ServiceAccountFile,
        ProjectId = c.ProjectId,
        DefaultBucket = c.DefaultBucket,
        AllowedBuckets = c.AllowedBuckets == null ? [] : [.. c.AllowedBuckets],
        ReadOnly = c.ReadOnly,
        AllowJobCredentials = c.AllowJobCredentials
    };
}
