using Azure;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Sas;
using Milvaion.Application.Interfaces.Files;
using System.Runtime.CompilerServices;

namespace Milvaion.Infrastructure.Services.Files;

/// <summary>
/// Azure Blob Storage. With a connection string that holds the account key, URLs are signed with it (service SAS);
/// with <see cref="AzureBlobFileStoreOptions.ServiceUri"/> and the default Azure credential, with a user delegation key.
/// </summary>
public sealed class AzureBlobFileStore : IFileStore
{
    private readonly BlobServiceClient _service;
    private readonly BlobContainerClient _container;
    private readonly bool _createContainer;
    private readonly SemaphoreSlim _readyLock = new(1, 1);
    private volatile bool _ready;

    /// <summary>
    /// Creates the clients from the options.
    /// </summary>
    public AzureBlobFileStore(AzureBlobFileStoreOptions options)
    {
        if (!string.IsNullOrWhiteSpace(options?.ConnectionString))
            _service = new BlobServiceClient(options.ConnectionString);
        else if (Uri.TryCreate(options?.ServiceUri, UriKind.Absolute, out var serviceUri))
            _service = new BlobServiceClient(serviceUri, new DefaultAzureCredential());
        else
            throw new InvalidOperationException("FileStore:AzureBlob needs a ConnectionString or a ServiceUri.");

        _container = _service.GetBlobContainerClient(string.IsNullOrWhiteSpace(options.Container) ? "milvaion-files" : options.Container.Trim());
        _createContainer = options.CreateContainer;
    }

    /// <inheritdoc/>
    public string Name => "AzureBlob";

    /// <inheritdoc/>
    public bool SupportsPresignedUrls => true;

    /// <inheritdoc/>
    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        await _container.GetBlobClient(key).UploadAsync(content, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = contentType ?? FileKeys.DefaultContentType }
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<Stream> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        try
        {
            var response = await _container.GetBlobClient(key).DownloadStreamingAsync(cancellationToken: cancellationToken);

            return response.Value.Content;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public async Task<FileObjectInfo> HeadAsync(string key, CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        try
        {
            var properties = (await _container.GetBlobClient(key).GetPropertiesAsync(cancellationToken: cancellationToken)).Value;

            return new FileObjectInfo(key, properties.ContentLength, properties.ContentType, properties.LastModified);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<FileObjectInfo> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        await foreach (var item in _container.GetBlobsAsync(new GetBlobsOptions { Prefix = prefix ?? string.Empty }, cancellationToken))
            yield return new FileObjectInfo(item.Name, item.Properties.ContentLength ?? 0, item.Properties.ContentType, item.Properties.LastModified);
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        await _container.GetBlobClient(key).DeleteIfExistsAsync(DeleteSnapshotsOption.IncludeSnapshots, cancellationToken: cancellationToken);
    }

    /// <inheritdoc/>
    public async Task CopyAsync(string sourceKey, string destinationKey, CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        // A server-side copy would need the source to be readable by URL; streaming works with every credential.
        var source = _container.GetBlobClient(sourceKey);
        var properties = (await source.GetPropertiesAsync(cancellationToken: cancellationToken)).Value;

        await using var content = (await source.DownloadStreamingAsync(cancellationToken: cancellationToken)).Value.Content;

        await PutAsync(destinationKey, content, properties.ContentType, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<Uri> PresignGetAsync(string key, TimeSpan expiry, string downloadName, CancellationToken cancellationToken = default)
    {
        var builder = new BlobSasBuilder(BlobSasPermissions.Read, DateTimeOffset.UtcNow.Add(expiry))
        {
            BlobContainerName = _container.Name,
            BlobName = key,
            Resource = "b"
        };

        if (!string.IsNullOrEmpty(downloadName))
            builder.ContentDisposition = FileContentDisposition.Attachment(downloadName);

        return await SignAsync(key, builder, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<PresignedUpload> PresignPutAsync(string key, TimeSpan expiry, string contentType, CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        var builder = new BlobSasBuilder(BlobSasPermissions.Create | BlobSasPermissions.Write, DateTimeOffset.UtcNow.Add(expiry))
        {
            BlobContainerName = _container.Name,
            BlobName = key,
            Resource = "b"
        };

        var url = await SignAsync(key, builder, cancellationToken);

        return new PresignedUpload(url, new Dictionary<string, string>
        {
            ["x-ms-blob-type"] = "BlockBlob",
            ["Content-Type"] = contentType ?? FileKeys.DefaultContentType
        });
    }

    /// <inheritdoc/>
    public async Task CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        if (!(await _container.ExistsAsync(cancellationToken)).Value)
            throw new InvalidOperationException($"Container '{_container.Name}' does not exist.");
    }

    private async Task<Uri> SignAsync(string key, BlobSasBuilder builder, CancellationToken cancellationToken)
    {
        var blob = _container.GetBlobClient(key);

        if (blob.CanGenerateSasUri)
            return blob.GenerateSasUri(builder);

        // Signed in with a token credential: sign with a user delegation key.
        var delegationKey = (await _service.GetUserDelegationKeyAsync(DateTimeOffset.UtcNow.AddMinutes(-5), builder.ExpiresOn, cancellationToken)).Value;

        return new BlobUriBuilder(blob.Uri) { Sas = builder.ToSasQueryParameters(delegationKey, _service.AccountName) }.ToUri();
    }

    private async Task EnsureReadyAsync(CancellationToken cancellationToken)
    {
        if (_ready || !_createContainer)
            return;

        await _readyLock.WaitAsync(cancellationToken);

        try
        {
            if (_ready)
                return;

            await _container.CreateIfNotExistsAsync(cancellationToken: cancellationToken);

            _ready = true;
        }
        finally
        {
            _readyLock.Release();
        }
    }
}
