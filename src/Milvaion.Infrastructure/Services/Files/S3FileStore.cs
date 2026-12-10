using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Milvaion.Application.Interfaces.Files;
using System.Net;
using System.Runtime.CompilerServices;

namespace Milvaion.Infrastructure.Services.Files;

/// <summary>
/// AWS S3 and S3-compatible services (SeaweedFS, MinIO, Cloudflare R2, ...). An S3-compatible service is reached through
/// <see cref="S3FileStoreOptions.ServiceUrl"/>, normally with path-style addressing.
/// </summary>
public sealed class S3FileStore : IFileStore, IDisposable
{
    private readonly IAmazonS3 _client;
    private readonly IAmazonS3 _presignClient;
    private readonly string _bucket;
    private readonly bool _createBucket;
    private readonly bool _presignOverHttp;
    private readonly SemaphoreSlim _readyLock = new(1, 1);
    private volatile bool _ready;

    /// <summary>
    /// Creates the clients from the options.
    /// </summary>
    public S3FileStore(S3FileStoreOptions options)
    {
        if (string.IsNullOrWhiteSpace(options?.Bucket))
            throw new InvalidOperationException("FileStore:S3:Bucket is required.");

        _bucket = options.Bucket.Trim();
        _createBucket = options.CreateBucket;
        _client = CreateClient(options, options.ServiceUrl);

        var publicUrl = string.IsNullOrWhiteSpace(options.PublicServiceUrl) ? options.ServiceUrl : options.PublicServiceUrl;

        // Presigning happens offline, so a second client pointed at the public address only signs.
        _presignClient = string.Equals(publicUrl, options.ServiceUrl, StringComparison.OrdinalIgnoreCase) ? _client : CreateClient(options, publicUrl);
        _presignOverHttp = publicUrl?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true;
    }

    /// <summary>
    /// Uses given clients. For tests.
    /// </summary>
    internal S3FileStore(IAmazonS3 client, string bucket)
    {
        _client = client;
        _presignClient = client;
        _bucket = bucket;
    }

    /// <inheritdoc/>
    public string Name => "S3";

    /// <inheritdoc/>
    public bool SupportsPresignedUrls => true;

    private static AmazonS3Client CreateClient(S3FileStoreOptions options, string serviceUrl)
    {
        var config = new AmazonS3Config
        {
            // S3-compatible services often reject the newer default checksum headers.
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
        };

        var region = string.IsNullOrWhiteSpace(options.Region) ? "us-east-1" : options.Region.Trim();

        if (string.IsNullOrWhiteSpace(serviceUrl))
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(region);
            config.ForcePathStyle = options.ForcePathStyle ?? false;
        }
        else
        {
            config.ServiceURL = serviceUrl.Trim();
            config.AuthenticationRegion = region;
            config.ForcePathStyle = options.ForcePathStyle ?? true;
        }

        return string.IsNullOrWhiteSpace(options.AccessKey)
            ? new AmazonS3Client(config)
            : new AmazonS3Client(new BasicAWSCredentials(options.AccessKey, options.SecretKey), config);
    }

    /// <inheritdoc/>
    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        // A stream of unknown length would need chunked signing, which several S3-compatible services lack: such a
        // stream is spooled to a temporary file first.
        Stream body = content;
        FileStream spool = null;

        if (!content.CanSeek)
        {
            spool = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
            await content.CopyToAsync(spool, cancellationToken);
            spool.Position = 0;
            body = spool;
        }

        try
        {
            await _client.PutObjectAsync(new PutObjectRequest
            {
                BucketName = _bucket,
                Key = key,
                InputStream = body,
                AutoCloseStream = false,
                ContentType = contentType ?? FileKeys.DefaultContentType,
                UseChunkEncoding = false
            }, cancellationToken);
        }
        finally
        {
            if (spool != null)
                await spool.DisposeAsync();
        }
    }

    /// <inheritdoc/>
    public async Task<Stream> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        try
        {
            var response = await _client.GetObjectAsync(_bucket, key, cancellationToken);

            return new ResponseStream(response);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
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
            var response = await _client.GetObjectMetadataAsync(_bucket, key, cancellationToken);

            return new FileObjectInfo(key, AsLong(response.ContentLength), response.Headers?.ContentType, AsDate(response.LastModified));
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<FileObjectInfo> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        var request = new ListObjectsV2Request { BucketName = _bucket, Prefix = prefix ?? string.Empty };

        while (true)
        {
            var response = await _client.ListObjectsV2Async(request, cancellationToken);

            foreach (var item in response.S3Objects ?? [])
                yield return new FileObjectInfo(item.Key, AsLong(item.Size), null, AsDate(item.LastModified));

            if (!Equals(response.IsTruncated, true) || string.IsNullOrEmpty(response.NextContinuationToken))
                yield break;

            request.ContinuationToken = response.NextContinuationToken;
        }
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        try
        {
            await _client.DeleteObjectAsync(_bucket, key, cancellationToken);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // Already gone.
        }
    }

    /// <inheritdoc/>
    public async Task CopyAsync(string sourceKey, string destinationKey, CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        await _client.CopyObjectAsync(new CopyObjectRequest
        {
            SourceBucket = _bucket,
            SourceKey = sourceKey,
            DestinationBucket = _bucket,
            DestinationKey = destinationKey
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<Uri> PresignGetAsync(string key, TimeSpan expiry, string downloadName, CancellationToken cancellationToken = default)
    {
        var request = new GetPreSignedUrlRequest
        {
            BucketName = _bucket,
            Key = key,
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.Add(expiry),
            Protocol = _presignOverHttp ? Protocol.HTTP : Protocol.HTTPS
        };

        if (!string.IsNullOrEmpty(downloadName))
            request.ResponseHeaderOverrides.ContentDisposition = FileContentDisposition.Attachment(downloadName);

        return new Uri(await _presignClient.GetPreSignedURLAsync(request));
    }

    /// <inheritdoc/>
    public async Task<PresignedUpload> PresignPutAsync(string key, TimeSpan expiry, string contentType, CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        var type = contentType ?? FileKeys.DefaultContentType;

        var url = await _presignClient.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = _bucket,
            Key = key,
            Verb = HttpVerb.PUT,
            Expires = DateTime.UtcNow.Add(expiry),
            ContentType = type,
            Protocol = _presignOverHttp ? Protocol.HTTP : Protocol.HTTPS
        });

        return new PresignedUpload(new Uri(url), new Dictionary<string, string> { ["Content-Type"] = type });
    }

    /// <inheritdoc/>
    public async Task CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        await EnsureReadyAsync(cancellationToken);

        await _client.ListObjectsV2Async(new ListObjectsV2Request { BucketName = _bucket, MaxKeys = 1 }, cancellationToken);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (!ReferenceEquals(_presignClient, _client))
            _presignClient.Dispose();

        _client.Dispose();
        _readyLock.Dispose();
    }

    private async Task EnsureReadyAsync(CancellationToken cancellationToken)
    {
        if (_ready || !_createBucket)
            return;

        await _readyLock.WaitAsync(cancellationToken);

        try
        {
            if (_ready)
                return;

            try
            {
                await _client.PutBucketAsync(new PutBucketRequest { BucketName = _bucket }, cancellationToken);
            }
            catch (AmazonS3Exception ex) when (ex.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists" || ex.StatusCode == HttpStatusCode.Conflict)
            {
                // Exists already.
            }

            _ready = true;
        }
        finally
        {
            _readyLock.Release();
        }
    }

    private static long AsLong(object value) => value is null ? 0 : Convert.ToInt64(value, System.Globalization.CultureInfo.InvariantCulture);

    private static DateTimeOffset? AsDate(object value) => value is DateTime date ? new DateTimeOffset(DateTime.SpecifyKind(date, date.Kind == DateTimeKind.Unspecified ? DateTimeKind.Utc : date.Kind)) : null;

    /// <summary>
    /// The body of a GetObject answer that disposes the answer with it.
    /// </summary>
    private sealed class ResponseStream(GetObjectResponse response) : Stream
    {
        private readonly Stream _inner = response.ResponseStream;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => AsLong(response.ContentLength);
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _inner.ReadAsync(buffer, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                response.Dispose();

            base.Dispose(disposing);
        }
    }
}
