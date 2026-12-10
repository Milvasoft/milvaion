using Milvasoft.Milvaion.Sdk.Models;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;

namespace Milvasoft.Milvaion.Sdk.Worker.Files;

/// <summary>
/// A request about files was refused or failed.
/// </summary>
public sealed class MilvaionFileException(string message, HttpStatusCode? statusCode = null, Exception inner = null) : Exception(message, inner)
{
    /// <summary>Status of the answer, when there was one.</summary>
    public HttpStatusCode? StatusCode { get; } = statusCode;
}

/// <summary>
/// Talks to the API's <c>/worker-files</c> endpoints and moves bytes to and from the URLs they hand out. One per API
/// address and key, shared by every job of the process.
/// </summary>
internal sealed class WorkerFilesClient
{
    private static readonly ConcurrentDictionary<string, WorkerFilesClient> _clients = new();

    // Without the API key: the URLs carry their own authorization, and a storage service must never see the key.
    private static readonly HttpClient _transfer = new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = Timeout.InfiniteTimeSpan };

    private readonly HttpClient _api;
    private readonly Uri _baseUri;
    private readonly TimeSpan _requestTimeout;

    private WorkerFilesClient(string baseUrl, string apiKey, int requestTimeoutSeconds, HttpMessageHandler handler)
    {
        _baseUri = new Uri(baseUrl.TrimEnd('/') + "/");
        _requestTimeout = TimeSpan.FromSeconds(Math.Max(1, requestTimeoutSeconds));

        // Redirects are refused: they would send the API key to another address.
        _api = new HttpClient(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(_baseUri, "api/v1/worker-files/"),
            Timeout = Timeout.InfiniteTimeSpan
        };

        _api.DefaultRequestHeaders.Add("X-ApiKey", apiKey);
    }

    /// <summary>
    /// The shared client for the worker's settings, or null when files are not configured.
    /// </summary>
    public static WorkerFilesClient For(WorkerOptions options)
    {
        var settings = options?.Files ?? new WorkerFileSettings();
        var (baseUrl, apiKey) = settings.Resolve(options);

        if (baseUrl is null)
            return null;

        return _clients.GetOrAdd($"{baseUrl}|{apiKey}", _ => new WorkerFilesClient(baseUrl, apiKey, settings.RequestTimeoutSeconds, null));
    }

    /// <summary>
    /// A client with its own handler. For tests.
    /// </summary>
    internal static WorkerFilesClient Create(string baseUrl, string apiKey, HttpMessageHandler apiHandler) => new(baseUrl, apiKey, 30, apiHandler);

    /// <summary>
    /// Handler used for the transfers. For tests.
    /// </summary>
    internal HttpClient Transfer { get; set; } = _transfer;

    public Task<FileUploadUrlResponse> CreateUploadUrlAsync(FileUploadUrlRequest request, CancellationToken cancellationToken)
        => PostAsync<FileUploadUrlResponse>("upload-url", request, cancellationToken);

    public Task<StoredFileInfo> CompleteAsync(FileUploadCompleteRequest request, CancellationToken cancellationToken)
        => PostAsync<StoredFileInfo>("complete", request, cancellationToken);

    public Task<FileDownloadUrlResponse> GetDownloadUrlAsync(string fileRef, CancellationToken cancellationToken)
        => PostAsync<FileDownloadUrlResponse>("download-url", new FileDownloadUrlRequest { Ref = fileRef }, cancellationToken);

    /// <summary>
    /// Sends a seekable stream to an upload URL from its current position.
    /// </summary>
    public async Task PutAsync(FileUploadUrlResponse upload, Stream content, long length, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(new HttpMethod(string.IsNullOrEmpty(upload.Method) ? "PUT" : upload.Method), Resolve(upload.UploadUrl));

        var body = new StreamContent(new NonDisposingStream(content));

        body.Headers.ContentLength = length;

        foreach (var (name, value) in upload.Headers ?? [])
        {
            if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
                body.Headers.ContentType = MediaTypeHeaderValue.Parse(value);
            else
                request.Headers.TryAddWithoutValidation(name, value);
        }

        request.Content = body;

        using var response = await Transfer.SendAsync(request, cancellationToken);

        if (!response.IsSuccessStatusCode)
            throw new MilvaionFileException($"The upload was refused with {(int)response.StatusCode} {response.ReasonPhrase}.", response.StatusCode);
    }

    /// <summary>
    /// Opens the content of a download URL.
    /// </summary>
    public async Task<Stream> GetAsync(string url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Resolve(url));

        var response = await Transfer.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            response.Dispose();

            throw new MilvaionFileException($"The download was refused with {(int)response.StatusCode} {response.ReasonPhrase}.", response.StatusCode);
        }

        return new ResponseOwningStream(await response.Content.ReadAsStreamAsync(cancellationToken), response);
    }

    /// <summary>
    /// An absolute URL as is; a relative one (served by the API) under the API's address.
    /// </summary>
    internal Uri Resolve(string url)
    {
        if (string.IsNullOrEmpty(url))
            throw new MilvaionFileException("The API returned no URL.");

        return Uri.TryCreate(url, UriKind.Absolute, out var absolute) && (absolute.Scheme == Uri.UriSchemeHttp || absolute.Scheme == Uri.UriSchemeHttps)
            ? absolute
            : new Uri(_baseUri, url.TrimStart('/'));
    }

    private async Task<T> PostAsync<T>(string path, object body, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_requestTimeout);

        HttpResponseMessage response;

        try
        {
            response = await _api.PostAsJsonAsync(path, body, GatewayJson.Options, timeout.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MilvaionFileException($"The API did not answer within {_requestTimeout.TotalSeconds:0} seconds.", inner: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new MilvaionFileException($"The API could not be reached: {ex.Message}", inner: ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                string message = null;

                try
                {
                    message = (await response.Content.ReadFromJsonAsync<ErrorBody>(GatewayJson.Options, cancellationToken))?.Message;
                }
                catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
                {
                    // Not one of ours (a proxy page): the status says enough.
                }

                throw new MilvaionFileException(message ?? $"The API answered {(int)response.StatusCode} {response.ReasonPhrase}.", response.StatusCode);
            }

            return await response.Content.ReadFromJsonAsync<T>(GatewayJson.Options, cancellationToken);
        }
    }

    private sealed class ErrorBody
    {
        public string Message { get; set; }
    }

    /// <summary>
    /// Keeps the caller's stream open when the request content is disposed.
    /// </summary>
    private sealed class NonDisposingStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;
        public override bool CanSeek => inner.CanSeek;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => inner.Position = value; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// A response body that disposes its response with it.
    /// </summary>
    private sealed class ResponseOwningStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => response.Content.Headers.ContentLength ?? throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
                response.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>
/// <see cref="IJobFiles"/> of one occurrence.
/// </summary>
internal sealed class JobFiles(WorkerFilesClient client, Guid occurrenceId, string workerId, Func<string> jobData) : IJobFiles
{
    /// <inheritdoc/>
    public bool IsAvailable => true;

    /// <inheritdoc/>
    public async Task<MilvaionFile> UploadAsync(Stream content, string name, string contentType = null, FileUploadOptions options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A file name is required.", nameof(name));

        // The upload needs the length up front (presigned S3 URLs refuse chunked bodies), so a stream that cannot seek
        // is spooled to a temporary file.
        FileStream spool = null;
        var body = content;

        try
        {
            if (!content.CanSeek)
            {
                spool = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.DeleteOnClose | FileOptions.Asynchronous);
                await content.CopyToAsync(spool, cancellationToken);
                spool.Position = 0;
                body = spool;
            }

            var start = body.Position;
            var length = body.Length - start;
            var checksum = Convert.ToHexStringLower(await SHA256.HashDataAsync(body, cancellationToken));

            body.Position = start;

            var upload = await client.CreateUploadUrlAsync(new FileUploadUrlRequest
            {
                OccurrenceId = occurrenceId == Guid.Empty ? null : occurrenceId,
                Name = name,
                ContentType = contentType,
                Size = length,
                RetentionDays = options?.RetentionDays,
                WorkerId = workerId
            }, cancellationToken);

            await client.PutAsync(upload, body, length, cancellationToken);

            var stored = await client.CompleteAsync(new FileUploadCompleteRequest { FileId = upload.FileId, Checksum = checksum }, cancellationToken);

            return MilvaionFile.From(stored);
        }
        finally
        {
            if (spool != null)
                await spool.DisposeAsync();
        }
    }

    /// <inheritdoc/>
    public async Task<MilvaionFile> UploadFileAsync(string path, string name = null, string contentType = null, FileUploadOptions options = null, CancellationToken cancellationToken = default)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);

        return await UploadAsync(file, string.IsNullOrWhiteSpace(name) ? Path.GetFileName(path) : name, contentType, options, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<Stream> DownloadAsync(string fileRef, CancellationToken cancellationToken = default)
    {
        var download = await GetDownloadUrlAsync(fileRef, cancellationToken);

        return await client.GetAsync(download.Url, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<string> DownloadToFileAsync(string fileRef, string path = null, CancellationToken cancellationToken = default)
    {
        var download = await GetDownloadUrlAsync(fileRef, cancellationToken);

        path ??= Path.Combine(Directory.CreateTempSubdirectory("milvaion-file-").FullName, SafeFileName(download.File?.Name));

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));

        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        await using (var content = await client.GetAsync(download.Url, cancellationToken))
        await using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            await content.CopyToAsync(file, cancellationToken);

        return path;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<string, string>> ResolveRefsAsync(string text = null, string directory = null, CancellationToken cancellationToken = default)
    {
        var refs = MilvaionFileRef.FindAll(text ?? jobData?.Invoke());
        var paths = new Dictionary<string, string>(StringComparer.Ordinal);

        if (refs.Count == 0)
            return paths;

        directory ??= Directory.CreateTempSubdirectory("milvaion-files-").FullName;

        foreach (var fileRef in refs)
        {
            // The id keeps two files of the same name apart.
            var path = Path.Combine(directory, fileRef.Id.ToString("N"), SafeFileName(fileRef.Name));

            paths[fileRef.ToString()] = await DownloadToFileAsync(fileRef.ToString(), path, cancellationToken);
        }

        return paths;
    }

    /// <inheritdoc/>
    public Task<FileDownloadUrlResponse> GetDownloadUrlAsync(string fileRef, CancellationToken cancellationToken = default)
    {
        if (!MilvaionFileRef.TryParse(fileRef, out _))
            throw new ArgumentException($"'{fileRef}' is not a Milvaion file ref (milvaion://<project>/<scope>/<id>/<name>).", nameof(fileRef));

        return client.GetDownloadUrlAsync(fileRef, cancellationToken);
    }

    /// <summary>
    /// A name safe on every file system.
    /// </summary>
    internal static string SafeFileName(string name)
    {
        var fileName = Path.GetFileName((name ?? string.Empty).Replace('\\', '/').Split('/').Last());
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string([.. fileName.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c)]).Trim().TrimStart('.');

        return safe.Length == 0 ? "file" : safe;
    }
}

/// <summary>
/// <see cref="IJobFiles"/> when the worker has no API address or key: every call explains what to configure.
/// </summary>
internal sealed class UnavailableJobFiles : IJobFiles
{
    public static readonly UnavailableJobFiles Instance = new();

    private const string _message = "Milvaion files need the API's address and a key with the WorkerGateway.Connect permission: set Worker:Files:ApiBaseUrl and Worker:Files:ApiKey, or use the Http or Grpc transport.";

    public bool IsAvailable => false;

    public Task<MilvaionFile> UploadAsync(Stream content, string name, string contentType = null, FileUploadOptions options = null, CancellationToken cancellationToken = default) => throw new InvalidOperationException(_message);

    public Task<MilvaionFile> UploadFileAsync(string path, string name = null, string contentType = null, FileUploadOptions options = null, CancellationToken cancellationToken = default) => throw new InvalidOperationException(_message);

    public Task<Stream> DownloadAsync(string fileRef, CancellationToken cancellationToken = default) => throw new InvalidOperationException(_message);

    public Task<string> DownloadToFileAsync(string fileRef, string path = null, CancellationToken cancellationToken = default) => throw new InvalidOperationException(_message);

    public Task<IReadOnlyDictionary<string, string>> ResolveRefsAsync(string text = null, string directory = null, CancellationToken cancellationToken = default) => throw new InvalidOperationException(_message);

    public Task<FileDownloadUrlResponse> GetDownloadUrlAsync(string fileRef, CancellationToken cancellationToken = default) => throw new InvalidOperationException(_message);
}
