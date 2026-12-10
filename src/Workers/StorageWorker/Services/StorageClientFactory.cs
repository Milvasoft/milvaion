using Microsoft.Extensions.Options;
using StorageWorker.Jobs;
using StorageWorker.Options;

namespace StorageWorker.Services;

/// <summary>
/// Resolves connections and creates provider clients.
/// </summary>
public interface IStorageClientFactory
{
    /// <summary>
    /// Worker options.
    /// </summary>
    StorageWorkerOptions Options { get; }

    /// <summary>
    /// Resolves a connection alias, bucket and job credentials.
    /// </summary>
    ResolvedStorageConnection Resolve(string connectionName, string bucket, StorageCredentials credentials);

    /// <summary>
    /// Creates a client for a resolved connection. The caller disposes it.
    /// </summary>
    IStorageClient Create(ResolvedStorageConnection connection);
}

/// <summary>
/// Default <see cref="IStorageClientFactory"/>.
/// </summary>
public sealed class StorageClientFactory(IOptions<StorageWorkerOptions> options) : IStorageClientFactory
{
    /// <inheritdoc/>
    public StorageWorkerOptions Options { get; } = options.Value;

    /// <inheritdoc/>
    public ResolvedStorageConnection Resolve(string connectionName, string bucket, StorageCredentials credentials)
        => StorageConnectionResolver.Resolve(Options, connectionName, bucket, credentials);

    /// <inheritdoc/>
    public IStorageClient Create(ResolvedStorageConnection connection) => connection.Config.Provider switch
    {
        StorageProviderType.S3 => new S3StorageClient(connection.Config),
        StorageProviderType.AzureBlob => new AzureBlobStorageClient(connection.Config),
        StorageProviderType.GoogleCloudStorage => new GcsStorageClient(connection.Config),
        _ => throw new NotSupportedException($"Storage provider '{connection.Config.Provider}' is not supported")
    };
}
