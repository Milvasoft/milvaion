using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Transfer;
using StorageWorker.Jobs;
using StorageWorker.Options;
using System.Net;
using System.Runtime.CompilerServices;

namespace StorageWorker.Services;

/// <summary>
/// Amazon S3 and S3-compatible servers (MinIO, SeaweedFS, R2, Wasabi, GCS interoperability).
/// </summary>
public sealed class S3StorageClient : IStorageClient
{
    private readonly AmazonS3Client _client;
    private readonly bool _useHttp;

    /// <summary>
    /// Creates a client for a resolved connection.
    /// </summary>
    public S3StorageClient(StorageConnectionConfig config)
    {
        var s3Config = new AmazonS3Config
        {
            ForcePathStyle = config.ForcePathStyle,
            // S3-compatible services (MinIO, SeaweedFS, Ceph...) often store the aws-chunked framing of the newer default
            // checksums as part of the object, or reject the headers. AWS itself takes either.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED
        };

        var region = string.IsNullOrWhiteSpace(config.Region) ? "us-east-1" : config.Region.Trim();

        if (!string.IsNullOrWhiteSpace(config.Endpoint))
        {
            s3Config.ServiceURL = config.Endpoint.Trim();
            s3Config.AuthenticationRegion = region;
            _useHttp = config.Endpoint.Trim().StartsWith("http://", StringComparison.OrdinalIgnoreCase);
        }
        else
            s3Config.RegionEndpoint = RegionEndpoint.GetBySystemName(region);

        if (!string.IsNullOrWhiteSpace(config.AccessKey))
        {
            AWSCredentials credentials = string.IsNullOrWhiteSpace(config.SessionToken)
                ? new BasicAWSCredentials(config.AccessKey, config.SecretKey)
                : new SessionAWSCredentials(config.AccessKey, config.SecretKey, config.SessionToken);

            _client = new AmazonS3Client(credentials, s3Config);
        }
        else
            _client = new AmazonS3Client(s3Config);
    }

    /// <inheritdoc/>
    public StorageProviderType Provider => StorageProviderType.S3;

    /// <inheritdoc/>
    public async IAsyncEnumerable<StorageObjectInfo> ListAsync(string bucket, string prefix, bool recursive, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var request = new ListObjectsV2Request
        {
            BucketName = bucket,
            Prefix = string.IsNullOrEmpty(prefix) ? null : prefix,
            Delimiter = recursive ? null : "/"
        };

        while (true)
        {
            var response = await Run(() => _client.ListObjectsV2Async(request, cancellationToken));

            foreach (var commonPrefix in response.CommonPrefixes ?? [])
                yield return new StorageObjectInfo { Key = commonPrefix, IsPrefix = true };

            foreach (var o in response.S3Objects ?? [])
            {
                yield return new StorageObjectInfo
                {
                    Key = o.Key,
                    Size = (long?)o.Size ?? 0,
                    ETag = o.ETag?.Trim('"'),
                    LastModified = ToOffset(o.LastModified)
                };
            }

            if (response.IsTruncated != true || string.IsNullOrEmpty(response.NextContinuationToken))
                yield break;

            request.ContinuationToken = response.NextContinuationToken;
        }
    }

    /// <inheritdoc/>
    public async Task<StorageObjectInfo> GetInfoAsync(string bucket, string key, CancellationToken cancellationToken)
    {
        try
        {
            var response = await _client.GetObjectMetadataAsync(new GetObjectMetadataRequest { BucketName = bucket, Key = key }, cancellationToken);

            return new StorageObjectInfo
            {
                Key = key,
                Size = response.ContentLength,
                ETag = response.ETag?.Trim('"'),
                LastModified = ToOffset(response.LastModified),
                ContentType = response.Headers?.ContentType
            };
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (AmazonS3Exception ex)
        {
            throw Translate(ex);
        }
    }

    /// <inheritdoc/>
    public async Task<StorageObjectInfo> UploadAsync(string bucket, string key, Stream content, string contentType, IDictionary<string, string> metadata, bool overwrite, CancellationToken cancellationToken)
    {
        if (!overwrite && await GetInfoAsync(bucket, key, cancellationToken) != null)
            throw new StorageObjectExistsException(bucket, key);

        var request = new TransferUtilityUploadRequest
        {
            BucketName = bucket,
            Key = key,
            InputStream = content,
            ContentType = contentType,
            AutoCloseStream = false
        };

        foreach (var (name, value) in metadata ?? new Dictionary<string, string>())
            request.Metadata.Add(name, value);

        using var transfer = new TransferUtility(_client);

        await Run(async () =>
        {
            await transfer.UploadAsync(request, cancellationToken);
            return true;
        });

        return await GetInfoAsync(bucket, key, cancellationToken) ?? new StorageObjectInfo { Key = key, Size = content.CanSeek ? content.Length : 0, ContentType = contentType };
    }

    /// <inheritdoc/>
    public async Task<StorageObjectInfo> DownloadAsync(string bucket, string key, Stream destination, CancellationToken cancellationToken)
    {
        GetObjectResponse response;

        try
        {
            response = await _client.GetObjectAsync(new GetObjectRequest { BucketName = bucket, Key = key }, cancellationToken);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (AmazonS3Exception ex)
        {
            throw Translate(ex);
        }

        using (response)
        {
            await response.ResponseStream.CopyToAsync(destination, cancellationToken);

            return new StorageObjectInfo
            {
                Key = key,
                Size = response.ContentLength,
                ETag = response.ETag?.Trim('"'),
                LastModified = ToOffset(response.LastModified),
                ContentType = response.Headers?.ContentType
            };
        }
    }

    /// <inheritdoc/>
    public Task CopyAsync(string sourceBucket, string sourceKey, string destinationBucket, string destinationKey, CancellationToken cancellationToken)
        => Run(() => _client.CopyObjectAsync(new CopyObjectRequest
        {
            SourceBucket = sourceBucket,
            SourceKey = sourceKey,
            DestinationBucket = destinationBucket,
            DestinationKey = destinationKey
        }, cancellationToken));

    /// <inheritdoc/>
    public async Task<bool> DeleteAsync(string bucket, string key, CancellationToken cancellationToken)
    {
        // S3 answers 204 whether or not the key existed, so existence is checked first
        if (await GetInfoAsync(bucket, key, cancellationToken) == null)
            return false;

        await Run(() => _client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = bucket, Key = key }, cancellationToken));

        return true;
    }

    /// <inheritdoc/>
    public async Task DeleteManyAsync(string bucket, IReadOnlyList<string> keys, CancellationToken cancellationToken)
    {
        foreach (var batch in keys.Chunk(1000))
        {
            var response = await Run(() => _client.DeleteObjectsAsync(new DeleteObjectsRequest
            {
                BucketName = bucket,
                Objects = [.. batch.Select(k => new KeyVersion { Key = k })],
                Quiet = true
            }, cancellationToken));

            if (response.DeleteErrors?.Count > 0)
            {
                var first = response.DeleteErrors[0];

                throw new StorageProviderException(0, $"{response.DeleteErrors.Count} object(s) could not be deleted, first: '{first.Key}' ({first.Code}: {first.Message}).", null);
            }
        }
    }

    /// <inheritdoc/>
    public async Task<string> GetPresignedUrlAsync(string bucket, string key, PresignMethod method, TimeSpan expiry, string contentType, CancellationToken cancellationToken)
    {
        var request = new GetPreSignedUrlRequest
        {
            BucketName = bucket,
            Key = key,
            Expires = DateTime.UtcNow.Add(expiry),
            Verb = method == PresignMethod.Put ? HttpVerb.PUT : HttpVerb.GET,
            Protocol = _useHttp ? Protocol.HTTP : Protocol.HTTPS
        };

        if (method == PresignMethod.Put && !string.IsNullOrWhiteSpace(contentType))
            request.ContentType = contentType;

        return await Run(() => _client.GetPreSignedURLAsync(request));
    }

    /// <inheritdoc/>
    public void Dispose() => _client.Dispose();

    private static DateTimeOffset? ToOffset(DateTime? value)
        => value is { } v ? new DateTimeOffset(DateTime.SpecifyKind(v.Kind == DateTimeKind.Local ? v.ToUniversalTime() : v, DateTimeKind.Utc)) : null;

    private static async Task<T> Run<T>(Func<Task<T>> call)
    {
        try
        {
            return await call();
        }
        catch (AmazonS3Exception ex)
        {
            throw Translate(ex);
        }
    }

    private static StorageProviderException Translate(AmazonS3Exception ex)
        => new((int)ex.StatusCode, $"S3 error {(int)ex.StatusCode} {ex.ErrorCode}: {ex.Message}", ex);
}
