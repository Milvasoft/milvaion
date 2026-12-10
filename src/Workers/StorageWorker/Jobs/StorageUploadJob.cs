using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using StorageWorker.Services;
using System.Net;

namespace StorageWorker.Jobs;

/// <summary>
/// Uploads inline content, a URL's content or a file of the working directory as an object.
/// </summary>
public class StorageUploadJob(IStorageClientFactory factory, IHttpClientFactory httpClientFactory, UrlSourcePolicy urlPolicy) : IAsyncJobWithResult<StorageUploadJobData, StorageUploadResult>
{
    /// <summary>
    /// Named HttpClient used for URL sources; its handler enforces <see cref="UrlSourcePolicy"/>.
    /// </summary>
    public const string UrlSourceClientName = "storage-url-source";

    /// <inheritdoc/>
    public Task<StorageUploadResult> ExecuteAsync(IJobContext context) => StorageJobSupport.RunAsync(context, async () =>
    {
        var data = context.GetData<StorageUploadJobData>() ?? throw new PermanentJobException("StorageUploadJobData is required but was null");

        var connection = factory.Resolve(data.Connection, data.Bucket, data.Credentials);
        var key = StorageKeys.NormalizeKey(data.Key);

        connection.EnsureWritable("Upload");

        var options = factory.Options;
        string tempFile = null;
        string localFile = null;
        string contentType = string.IsNullOrWhiteSpace(data.ContentType) ? null : data.ContentType.Trim();
        Stream content;

        switch (data.Source)
        {
            case UploadSource.Content:
                content = new MemoryStream(StorageLimits.DecodeInlineContent(data.Content, data.ContentEncoding, options.MaxInlineContentBytes), writable: false);
                break;

            case UploadSource.Url:
                tempFile = StorageJobSupport.NewTempFile(options.WorkingDirectory);
                var downloadedType = await DownloadUrlAsync(data, tempFile, context);
                contentType ??= downloadedType;
                content = File.OpenRead(tempFile);
                break;

            case UploadSource.LocalFile:
                localFile = StorageKeys.ResolveLocalPath(options.WorkingDirectory, data.LocalPath);

                if (!File.Exists(localFile))
                    throw new PermanentJobException($"Local file '{data.LocalPath}' does not exist in the working directory.");

                content = File.OpenRead(localFile);
                break;

            default:
                throw new PermanentJobException($"Unknown upload source: {data.Source}");
        }

        contentType ??= ContentTypes.Guess(key);

        try
        {
            using var client = factory.Create(connection);

            context.LogInformation($"Uploading {content.Length} byte(s) from {data.Source} to '{connection.Bucket}/{key}' on '{connection.Name}' ({connection.Config.Provider})");

            StorageObjectInfo info;

            await using (content)
                info = await client.UploadAsync(connection.Bucket, key, content, contentType, data.Metadata, data.Overwrite, context.CancellationToken);

            context.LogInformation($"Uploaded '{key}' ({info.Size} byte(s), ETag {info.ETag})");

            if (localFile != null && data.DeleteLocalFile)
                StorageJobSupport.TryDelete(localFile);

            return new StorageUploadResult
            {
                Connection = connection.Name,
                Bucket = connection.Bucket,
                Key = key,
                Size = info.Size,
                ETag = info.ETag,
                ContentType = info.ContentType ?? contentType,
                Uri = StorageKeys.ObjectUri(connection.Config.Provider, connection.Bucket, key)
            };
        }
        finally
        {
            StorageJobSupport.TryDelete(tempFile);
        }
    });

    private async Task<string> DownloadUrlAsync(StorageUploadJobData data, string targetFile, IJobContext context)
    {
        var uri = urlPolicy.EnsureUrlAllowed(data.Url);
        var maxBytes = urlPolicy.Options.MaxBytes;

        // The URL is not logged: its query string may carry a resolved secret
        context.LogInformation($"Downloading source from host '{uri.IdnHost}'");

        var client = httpClientFactory.CreateClient(UrlSourceClientName);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);

        if (urlPolicy.Options.TimeoutSeconds > 0)
            timeout.CancelAfter(TimeSpan.FromSeconds(urlPolicy.Options.TimeoutSeconds));

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);

        foreach (var (name, value) in data.UrlHeaders ?? [])
            if (!request.Headers.TryAddWithoutValidation(name, value))
                throw new PermanentJobException($"Header '{name}' cannot be set on the URL request.");

        HttpResponseMessage response;

        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (HttpRequestException ex) when (FindBlocked(ex) is { } blocked)
        {
            throw new PermanentJobException(blocked.Message, ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var message = $"URL source answered {(int)response.StatusCode} {response.ReasonPhrase}";

                if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.Gone or HttpStatusCode.BadRequest)
                    throw new PermanentJobException(message);

                throw new HttpRequestException(message);
            }

            if (maxBytes > 0 && response.Content.Headers.ContentLength > maxBytes)
                throw new PermanentJobException($"URL source is {response.Content.Headers.ContentLength} bytes, over this worker's limit of {maxBytes} (StorageWorker:UrlSource:MaxBytes).");

            await using var source = await response.Content.ReadAsStreamAsync(timeout.Token);
            await using var target = File.Create(targetFile);

            var buffer = new byte[81920];
            long total = 0;
            int read;

            while ((read = await source.ReadAsync(buffer, timeout.Token)) > 0)
            {
                total += read;

                if (maxBytes > 0 && total > maxBytes)
                    throw new PermanentJobException($"URL source is over this worker's limit of {maxBytes} bytes (StorageWorker:UrlSource:MaxBytes).");

                await target.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
            }

            context.LogInformation($"Downloaded {total} byte(s) from the URL source");

            return response.Content.Headers.ContentType?.ToString();
        }
    }

    private static UrlSourceBlockedException FindBlocked(Exception ex)
    {
        for (var current = ex; current != null; current = current.InnerException)
            if (current is UrlSourceBlockedException blocked)
                return blocked;

        return null;
    }
}
