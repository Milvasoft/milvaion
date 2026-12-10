namespace Milvaion.Application.Interfaces.Files;

/// <summary>
/// Object storage behind Milvaion's files: local disk, S3-compatible storage or Azure Blob Storage. Keys are paths with
/// '/' separators, already prefixed by the caller (see <see cref="FileKeys"/>).
/// </summary>
public interface IFileStore
{
    /// <summary>Provider name, for messages and the health check.</summary>
    string Name { get; }

    /// <summary>
    /// Whether <see cref="PresignGetAsync"/> and <see cref="PresignPutAsync"/> give URLs of the storage service itself.
    /// When false they return null and the API signs URLs of its own.
    /// </summary>
    bool SupportsPresignedUrls { get; }

    /// <summary>Writes an object, replacing one with the same key.</summary>
    Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default);

    /// <summary>Opens an object for reading, or null when there is none.</summary>
    Task<Stream> GetAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Size and type of an object, or null when there is none.</summary>
    Task<FileObjectInfo> HeadAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Lists the objects whose key starts with <paramref name="prefix"/>.</summary>
    IAsyncEnumerable<FileObjectInfo> ListAsync(string prefix, CancellationToken cancellationToken = default);

    /// <summary>Deletes an object. Deleting a missing object is not an error.</summary>
    Task DeleteAsync(string key, CancellationToken cancellationToken = default);

    /// <summary>Copies an object to another key.</summary>
    Task CopyAsync(string sourceKey, string destinationKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// A URL that downloads the object until <paramref name="expiry"/> passes, saved as <paramref name="downloadName"/>,
    /// or null when the provider cannot presign.
    /// </summary>
    Task<Uri> PresignGetAsync(string key, TimeSpan expiry, string downloadName, CancellationToken cancellationToken = default);

    /// <summary>
    /// A URL that accepts a PUT of the object until <paramref name="expiry"/> passes, or null when the provider cannot
    /// presign. The upload must carry the headers in <see cref="PresignedUpload.Headers"/>.
    /// </summary>
    Task<PresignedUpload> PresignPutAsync(string key, TimeSpan expiry, string contentType, CancellationToken cancellationToken = default);

    /// <summary>Checks that the store answers. Throws when it does not.</summary>
    Task CheckHealthAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// An object in the store.
/// </summary>
/// <param name="Key">Key of the object.</param>
/// <param name="Size">Size in bytes.</param>
/// <param name="ContentType">MIME type, when the store keeps one.</param>
/// <param name="LastModified">When it was written, when the store says.</param>
public sealed record FileObjectInfo(string Key, long Size, string ContentType, DateTimeOffset? LastModified);

/// <summary>
/// A presigned upload.
/// </summary>
/// <param name="Url">URL to PUT the bytes to.</param>
/// <param name="Headers">Headers the PUT must carry.</param>
public sealed record PresignedUpload(Uri Url, IReadOnlyDictionary<string, string> Headers);
