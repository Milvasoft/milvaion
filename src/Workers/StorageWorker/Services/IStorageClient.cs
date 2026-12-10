using StorageWorker.Jobs;
using StorageWorker.Options;

namespace StorageWorker.Services;

/// <summary>
/// Object operations one provider implements. Bucket and key are already validated.
/// </summary>
public interface IStorageClient : IDisposable
{
    /// <summary>
    /// Provider of this client.
    /// </summary>
    StorageProviderType Provider { get; }

    /// <summary>
    /// Lists objects under a prefix. Non-recursive listings use "/" as delimiter and also yield the sub-folders with
    /// <see cref="StorageObjectInfo.IsPrefix"/> set.
    /// </summary>
    IAsyncEnumerable<StorageObjectInfo> ListAsync(string bucket, string prefix, bool recursive, CancellationToken cancellationToken);

    /// <summary>
    /// Metadata of one object, or null when it does not exist.
    /// </summary>
    Task<StorageObjectInfo> GetInfoAsync(string bucket, string key, CancellationToken cancellationToken);

    /// <summary>
    /// Uploads a seekable stream. When <paramref name="overwrite"/> is false an existing object makes the call fail.
    /// </summary>
    Task<StorageObjectInfo> UploadAsync(string bucket, string key, Stream content, string contentType, IDictionary<string, string> metadata, bool overwrite, CancellationToken cancellationToken);

    /// <summary>
    /// Writes an object into a stream. Returns null when it does not exist.
    /// </summary>
    Task<StorageObjectInfo> DownloadAsync(string bucket, string key, Stream destination, CancellationToken cancellationToken);

    /// <summary>
    /// Copies an object inside this connection, server-side.
    /// </summary>
    Task CopyAsync(string sourceBucket, string sourceKey, string destinationBucket, string destinationKey, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes one object. Returns false when it did not exist (where the provider tells).
    /// </summary>
    Task<bool> DeleteAsync(string bucket, string key, CancellationToken cancellationToken);

    /// <summary>
    /// Deletes several objects, in batches where the provider supports it.
    /// </summary>
    Task DeleteManyAsync(string bucket, IReadOnlyList<string> keys, CancellationToken cancellationToken);

    /// <summary>
    /// A presigned URL for one object.
    /// </summary>
    Task<string> GetPresignedUrlAsync(string bucket, string key, PresignMethod method, TimeSpan expiry, string contentType, CancellationToken cancellationToken);
}

/// <summary>
/// Thrown by clients when an upload with overwrite disabled finds an existing object.
/// </summary>
public sealed class StorageObjectExistsException(string bucket, string key) : Exception($"Object '{key}' already exists in '{bucket}' and Overwrite is false.");

/// <summary>
/// A provider error with its HTTP status, so jobs can tell permanent errors from transient ones.
/// </summary>
public sealed class StorageProviderException(int statusCode, string message, Exception inner) : Exception(message, inner)
{
    /// <summary>
    /// HTTP status of the provider's answer, 0 when unknown.
    /// </summary>
    public int StatusCode { get; } = statusCode;
}
