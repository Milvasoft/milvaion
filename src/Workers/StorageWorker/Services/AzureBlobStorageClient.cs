using Azure;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using StorageWorker.Jobs;
using StorageWorker.Options;
using System.Runtime.CompilerServices;

namespace StorageWorker.Services;

/// <summary>
/// Azure Blob Storage. Buckets are containers.
/// </summary>
public sealed class AzureBlobStorageClient : IStorageClient
{
    private readonly BlobServiceClient _service;

    /// <summary>
    /// Creates a client for a resolved connection.
    /// </summary>
    public AzureBlobStorageClient(StorageConnectionConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.ConnectionString))
            _service = new BlobServiceClient(config.ConnectionString);
        else if (!string.IsNullOrWhiteSpace(config.AccountKey))
            _service = new BlobServiceClient(new Uri(config.AccountUrl), new StorageSharedKeyCredential(config.AccountName, config.AccountKey));
        else
            _service = new BlobServiceClient(new Uri(config.AccountUrl), new AzureSasCredential(config.SasToken.TrimStart('?')));
    }

    /// <inheritdoc/>
    public StorageProviderType Provider => StorageProviderType.AzureBlob;

    /// <inheritdoc/>
    public async IAsyncEnumerable<StorageObjectInfo> ListAsync(string bucket, string prefix, bool recursive, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var container = _service.GetBlobContainerClient(bucket);
        var effectivePrefix = string.IsNullOrEmpty(prefix) ? null : prefix;

        if (recursive)
        {
            var blobs = container.GetBlobsAsync(BlobTraits.None, BlobStates.None, effectivePrefix, cancellationToken);

            await using var enumerator = blobs.GetAsyncEnumerator(cancellationToken);

            while (await Run(async () => await enumerator.MoveNextAsync()))
                yield return ToInfo(enumerator.Current);
        }
        else
        {
            var items = container.GetBlobsByHierarchyAsync(BlobTraits.None, BlobStates.None, "/", effectivePrefix, cancellationToken);

            await using var enumerator = items.GetAsyncEnumerator(cancellationToken);

            while (await Run(async () => await enumerator.MoveNextAsync()))
            {
                var item = enumerator.Current;

                yield return item.IsPrefix ? new StorageObjectInfo { Key = item.Prefix, IsPrefix = true } : ToInfo(item.Blob);
            }
        }
    }

    /// <inheritdoc/>
    public async Task<StorageObjectInfo> GetInfoAsync(string bucket, string key, CancellationToken cancellationToken)
    {
        try
        {
            var properties = (await Blob(bucket, key).GetPropertiesAsync(cancellationToken: cancellationToken)).Value;

            return new StorageObjectInfo
            {
                Key = key,
                Size = properties.ContentLength,
                ETag = properties.ETag.ToString().Trim('"'),
                LastModified = properties.LastModified,
                ContentType = properties.ContentType
            };
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
        catch (RequestFailedException ex)
        {
            throw Translate(ex);
        }
    }

    /// <inheritdoc/>
    public async Task<StorageObjectInfo> UploadAsync(string bucket, string key, Stream content, string contentType, IDictionary<string, string> metadata, bool overwrite, CancellationToken cancellationToken)
    {
        var options = new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = contentType },
            Metadata = metadata,
            Conditions = overwrite ? null : new BlobRequestConditions { IfNoneMatch = ETag.All }
        };

        try
        {
            var response = await Blob(bucket, key).UploadAsync(content, options, cancellationToken);

            return new StorageObjectInfo
            {
                Key = key,
                Size = content.CanSeek ? content.Length : 0,
                ETag = response.Value.ETag.ToString().Trim('"'),
                LastModified = response.Value.LastModified,
                ContentType = contentType
            };
        }
        catch (RequestFailedException ex) when (!overwrite && ex.Status is 409 or 412)
        {
            throw new StorageObjectExistsException(bucket, key);
        }
        catch (RequestFailedException ex)
        {
            throw Translate(ex);
        }
    }

    /// <inheritdoc/>
    public async Task<StorageObjectInfo> DownloadAsync(string bucket, string key, Stream destination, CancellationToken cancellationToken)
    {
        try
        {
            var result = (await Blob(bucket, key).DownloadStreamingAsync(cancellationToken: cancellationToken)).Value;

            await using (result.Content)
                await result.Content.CopyToAsync(destination, cancellationToken);

            return new StorageObjectInfo
            {
                Key = key,
                Size = result.Details.ContentLength,
                ETag = result.Details.ETag.ToString().Trim('"'),
                LastModified = result.Details.LastModified,
                ContentType = result.Details.ContentType
            };
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
        catch (RequestFailedException ex)
        {
            throw Translate(ex);
        }
    }

    /// <inheritdoc/>
    public async Task CopyAsync(string sourceBucket, string sourceKey, string destinationBucket, string destinationKey, CancellationToken cancellationToken)
    {
        try
        {
            var operation = await Blob(destinationBucket, destinationKey).StartCopyFromUriAsync(Blob(sourceBucket, sourceKey).Uri, cancellationToken: cancellationToken);

            await operation.WaitForCompletionAsync(cancellationToken);
        }
        catch (RequestFailedException ex)
        {
            throw Translate(ex);
        }
    }

    /// <inheritdoc/>
    public async Task<bool> DeleteAsync(string bucket, string key, CancellationToken cancellationToken)
    {
        try
        {
            return (await Blob(bucket, key).DeleteIfExistsAsync(cancellationToken: cancellationToken)).Value;
        }
        catch (RequestFailedException ex)
        {
            throw Translate(ex);
        }
    }

    /// <inheritdoc/>
    public async Task DeleteManyAsync(string bucket, IReadOnlyList<string> keys, CancellationToken cancellationToken)
    {
        foreach (var key in keys)
            await DeleteAsync(bucket, key, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<string> GetPresignedUrlAsync(string bucket, string key, PresignMethod method, TimeSpan expiry, string contentType, CancellationToken cancellationToken)
    {
        var blob = Blob(bucket, key);

        if (!blob.CanGenerateSasUri)
            throw new StorageProviderException(400, "This Azure connection cannot sign URLs: it needs an account key (ConnectionString with AccountKey, or AccountName/AccountKey).", null);

        var permissions = method == PresignMethod.Put ? BlobSasPermissions.Create | BlobSasPermissions.Write : BlobSasPermissions.Read;

        return Task.FromResult(blob.GenerateSasUri(permissions, DateTimeOffset.UtcNow.Add(expiry)).ToString());
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        // BlobServiceClient holds no unmanaged resources
    }

    private BlobClient Blob(string bucket, string key) => _service.GetBlobContainerClient(bucket).GetBlobClient(key);

    private static StorageObjectInfo ToInfo(BlobItem blob) => new()
    {
        Key = blob.Name,
        Size = blob.Properties?.ContentLength ?? 0,
        ETag = blob.Properties?.ETag?.ToString().Trim('"'),
        LastModified = blob.Properties?.LastModified,
        ContentType = blob.Properties?.ContentType
    };

    private static async Task<T> Run<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (RequestFailedException ex)
        {
            throw Translate(ex);
        }
    }

    private static StorageProviderException Translate(RequestFailedException ex)
        => new(ex.Status, $"Azure Blob error {ex.Status} {ex.ErrorCode}: {ex.Message}", ex);
}
