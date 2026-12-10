using Google;
using Google.Apis.Auth.OAuth2;
using Google.Cloud.Storage.V1;
using StorageWorker.Jobs;
using StorageWorker.Options;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using GcsObject = Google.Apis.Storage.v1.Data.Object;

namespace StorageWorker.Services;

/// <summary>
/// Google Cloud Storage through its native JSON API. For the S3 interoperability endpoint use an S3 connection instead.
/// </summary>
public sealed class GcsStorageClient : IStorageClient
{
    private readonly StorageClient _client;
    private readonly GoogleCredential _credential;

    /// <summary>
    /// Creates a client for a resolved connection.
    /// </summary>
    public GcsStorageClient(StorageConnectionConfig config)
    {
        if (!string.IsNullOrWhiteSpace(config.ServiceAccountJson))
            _credential = FromServiceAccountJson(config.ServiceAccountJson);
        else if (!string.IsNullOrWhiteSpace(config.ServiceAccountFile))
            _credential = FromServiceAccountJson(File.ReadAllText(config.ServiceAccountFile));

        var builder = new StorageClientBuilder();

        if (!string.IsNullOrWhiteSpace(config.Endpoint))
            builder.BaseUri = config.Endpoint.Trim();

        if (_credential != null)
            builder.GoogleCredential = _credential;
        else if (!string.IsNullOrWhiteSpace(config.Endpoint))
            builder.UnauthenticatedAccess = true; // emulators such as fake-gcs-server

        _client = builder.Build();
    }

    /// <summary>
    /// Reads a service account key. Other credential types (external account configurations can make the library read files or
    /// call URLs they name) are refused.
    /// </summary>
    internal static GoogleCredential FromServiceAccountJson(string json)
    {
        string type;

        try
        {
            using var document = JsonDocument.Parse(json);

            type = document.RootElement.TryGetProperty("type", out var t) ? t.GetString() : null;
        }
        catch (JsonException ex)
        {
            throw new FormatException("ServiceAccountJson is not valid JSON.", ex);
        }

        if (type != "service_account")
            throw new FormatException("ServiceAccountJson must be a service account key (\"type\": \"service_account\").");

        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(json));

        return GoogleCredential.FromServiceAccountCredential(ServiceAccountCredential.FromServiceAccountData(stream));
    }

    /// <inheritdoc/>
    public StorageProviderType Provider => StorageProviderType.GoogleCloudStorage;

    /// <inheritdoc/>
    public async IAsyncEnumerable<StorageObjectInfo> ListAsync(string bucket, string prefix, bool recursive, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var pages = _client.ListObjectsAsync(bucket, string.IsNullOrEmpty(prefix) ? null : prefix, new ListObjectsOptions { Delimiter = recursive ? null : "/" })
                           .AsRawResponses();

        await using var enumerator = pages.GetAsyncEnumerator(cancellationToken);

        while (await Run(async () => await enumerator.MoveNextAsync()))
        {
            var page = enumerator.Current;

            foreach (var folder in page.Prefixes ?? [])
                yield return new StorageObjectInfo { Key = folder, IsPrefix = true };

            foreach (var o in page.Items ?? [])
                yield return ToInfo(o);
        }
    }

    /// <inheritdoc/>
    public async Task<StorageObjectInfo> GetInfoAsync(string bucket, string key, CancellationToken cancellationToken)
    {
        try
        {
            return ToInfo(await _client.GetObjectAsync(bucket, key, cancellationToken: cancellationToken));
        }
        catch (GoogleApiException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (GoogleApiException ex)
        {
            throw Translate(ex);
        }
    }

    /// <inheritdoc/>
    public async Task<StorageObjectInfo> UploadAsync(string bucket, string key, Stream content, string contentType, IDictionary<string, string> metadata, bool overwrite, CancellationToken cancellationToken)
    {
        var destination = new GcsObject
        {
            Bucket = bucket,
            Name = key,
            ContentType = contentType,
            Metadata = metadata == null ? null : new Dictionary<string, string>(metadata)
        };

        try
        {
            var options = overwrite ? null : new UploadObjectOptions { IfGenerationMatch = 0 };

            return ToInfo(await _client.UploadObjectAsync(destination, content, options, cancellationToken));
        }
        catch (GoogleApiException ex) when (!overwrite && ex.HttpStatusCode == HttpStatusCode.PreconditionFailed)
        {
            throw new StorageObjectExistsException(bucket, key);
        }
        catch (GoogleApiException ex)
        {
            throw Translate(ex);
        }
    }

    /// <inheritdoc/>
    public async Task<StorageObjectInfo> DownloadAsync(string bucket, string key, Stream destination, CancellationToken cancellationToken)
    {
        try
        {
            return ToInfo(await _client.DownloadObjectAsync(bucket, key, destination, cancellationToken: cancellationToken));
        }
        catch (GoogleApiException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (GoogleApiException ex)
        {
            throw Translate(ex);
        }
    }

    /// <inheritdoc/>
    public async Task CopyAsync(string sourceBucket, string sourceKey, string destinationBucket, string destinationKey, CancellationToken cancellationToken)
    {
        try
        {
            await _client.CopyObjectAsync(sourceBucket, sourceKey, destinationBucket, destinationKey, cancellationToken: cancellationToken);
        }
        catch (GoogleApiException ex)
        {
            throw Translate(ex);
        }
    }

    /// <inheritdoc/>
    public async Task<bool> DeleteAsync(string bucket, string key, CancellationToken cancellationToken)
    {
        try
        {
            await _client.DeleteObjectAsync(bucket, key, cancellationToken: cancellationToken);

            return true;
        }
        catch (GoogleApiException ex) when (ex.HttpStatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
        catch (GoogleApiException ex)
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
    public async Task<string> GetPresignedUrlAsync(string bucket, string key, PresignMethod method, TimeSpan expiry, string contentType, CancellationToken cancellationToken)
    {
        if (_credential == null)
            throw new StorageProviderException(400, "This GCS connection cannot sign URLs: it needs a service account (ServiceAccountJson or ServiceAccountFile).", null);

        var signer = UrlSigner.FromCredential(_credential);

        return await signer.SignAsync(bucket, key, expiry, method == PresignMethod.Put ? HttpMethod.Put : HttpMethod.Get, cancellationToken: cancellationToken);
    }

    /// <inheritdoc/>
    public void Dispose() => _client.Dispose();

    private static StorageObjectInfo ToInfo(GcsObject o) => o == null ? null : new StorageObjectInfo
    {
        Key = o.Name,
        Size = (long)(o.Size ?? 0),
        ETag = o.ETag?.Trim('"'),
        LastModified = o.UpdatedDateTimeOffset,
        ContentType = o.ContentType
    };

    private static async Task<T> Run<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (GoogleApiException ex)
        {
            throw Translate(ex);
        }
    }

    private static StorageProviderException Translate(GoogleApiException ex)
        => new((int)ex.HttpStatusCode, $"GCS error {(int)ex.HttpStatusCode}: {ex.Message}", ex);
}
