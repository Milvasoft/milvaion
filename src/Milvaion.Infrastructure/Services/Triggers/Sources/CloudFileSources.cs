using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Azure;
using Azure.Core.Pipeline;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Google;
using Google.Apis.Auth.OAuth2;
using Google.Cloud.Storage.V1;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Infrastructure.Services.Notifications;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Triggers.Sources;

/// <summary>
/// Blobs below a prefix of an Azure Blob Storage container.
/// </summary>
internal sealed class AzureBlobFileSource(BlobContainerClient container, FileTriggerConfig config, GlobPattern glob) : IFileTriggerSource
{
    public static async Task<AzureBlobFileSource> OpenAsync(FileTriggerConfig config, string connectionString, GlobPattern glob, bool allowPrivate, CancellationToken cancellationToken)
    {
        BlobServiceClient service;

        try
        {
            service = new BlobServiceClient(connectionString, new BlobClientOptions
            {
                Transport = new HttpClientTransport(new HttpClient(OutboundAddressGuard.CreateHandler(allowPrivate)) { Timeout = TimeSpan.FromSeconds(60) }),
                Retry = { MaxRetries = 2 },
            });
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or InvalidOperationException)
        {
            throw new EventTriggerException("The connection secret of an Azure Blob trigger must be the storage account's connection string.");
        }

        await TriggerNetwork.ResolveAsync(service.Uri.Host, allowPrivate, cancellationToken);

        return new AzureBlobFileSource(service.GetBlobContainerClient(config.Bucket), config, glob);
    }

    public async Task<List<FoundFile>> ListAsync(CancellationToken cancellationToken)
    {
        var files = new List<FoundFile>();

        try
        {
            if (config.Recursive)
            {
                await foreach (var blob in container.GetBlobsAsync(new GetBlobsOptions { Prefix = NullIfEmpty(config.Prefix) }, cancellationToken))
                {
                    Add(files, blob);

                    if (files.Count >= 10_000)
                        break;
                }
            }
            else
            {
                await foreach (var item in container.GetBlobsByHierarchyAsync(new GetBlobsByHierarchyOptions { Prefix = NullIfEmpty(config.Prefix), Delimiter = "/" }, cancellationToken))
                {
                    if (item.IsBlob)
                        Add(files, item.Blob);

                    if (files.Count >= 10_000)
                        break;
                }
            }
        }
        catch (RequestFailedException ex)
        {
            throw new EventTriggerException(ex.Status == 404
                ? $"The container '{config.Bucket}' does not exist."
                : $"The container '{config.Bucket}' could not be listed: {ex.ErrorCode ?? ex.Message}");
        }

        return [.. files.OrderBy(f => f.ModifiedAt).ThenBy(f => f.Path, StringComparer.Ordinal)];
    }

    private void Add(List<FoundFile> files, BlobItem blob)
    {
        if (blob.Name.EndsWith('/'))
            return;

        var relative = CloudPaths.RelativeOf(blob.Name, config.Prefix);

        if (glob.IsMatch(relative))
            files.Add(new FoundFile(blob.Name, relative, blob.Properties.ContentLength ?? 0, blob.Properties.LastModified?.UtcDateTime, blob.Properties.ETag?.ToString().Trim('"')));
    }

    public async Task AfterAsync(FoundFile file, CancellationToken cancellationToken)
    {
        try
        {
            var source = container.GetBlobClient(file.Path);

            if (config.AfterProcessing == "move")
            {
                var target = container.GetBlobClient(CloudPaths.Target(config.MoveTo, file.RelativePath));
                var copy = await target.StartCopyFromUriAsync(source.Uri, cancellationToken: cancellationToken);

                await copy.WaitForCompletionAsync(TimeSpan.FromSeconds(1), cancellationToken);
            }

            if (config.AfterProcessing is "move" or "delete")
                await source.DeleteIfExistsAsync(cancellationToken: cancellationToken);
        }
        catch (RequestFailedException ex)
        {
            throw new EventTriggerException($"The run of '{file.Path}' was started, but the blob could not be {(config.AfterProcessing == "move" ? "moved" : "deleted")}: {ex.ErrorCode ?? ex.Message}");
        }
    }

    public JsonObject ToEvent(FoundFile file) => CloudPaths.Event("azureBlob", config.Bucket, file);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static string NullIfEmpty(string text) => string.IsNullOrEmpty(text) ? null : text;
}

/// <summary>
/// Objects below a prefix of a Google Cloud Storage bucket.
/// </summary>
internal sealed class GcsFileSource(StorageClient client, FileTriggerConfig config, GlobPattern glob) : IFileTriggerSource
{
    public static async Task<GcsFileSource> OpenAsync(FileTriggerConfig config, string keyJson, GlobPattern glob, bool allowPrivate, CancellationToken cancellationToken)
    {
        var builder = new StorageClientBuilder();

        if (config.ServiceUrl != null)
        {
            var endpoint = new Uri(config.ServiceUrl);

            await TriggerNetwork.ResolveAsync(endpoint.Host, allowPrivate, cancellationToken);

            builder.BaseUri = $"{config.ServiceUrl.TrimEnd('/')}/storage/v1/";

            if (keyJson == null)
                builder.UnauthenticatedAccess = true;
        }

        if (keyJson != null)
        {
            try
            {
                builder.GoogleCredential = CredentialFactory.FromJson<ServiceAccountCredential>(keyJson).ToGoogleCredential();
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or Newtonsoft.Json.JsonException)
            {
                throw new EventTriggerException("The connection secret of a Google Cloud Storage trigger must be the JSON key of a service account.");
            }
        }

        return new GcsFileSource(await builder.BuildAsync(cancellationToken), config, glob);
    }

    public async Task<List<FoundFile>> ListAsync(CancellationToken cancellationToken)
    {
        var files = new List<FoundFile>();

        try
        {
            await foreach (var item in client.ListObjectsAsync(config.Bucket, string.IsNullOrEmpty(config.Prefix) ? null : config.Prefix, new ListObjectsOptions { Delimiter = config.Recursive ? null : "/" }).WithCancellation(cancellationToken))
            {
                if (item.Name.EndsWith('/'))
                    continue;

                var relative = CloudPaths.RelativeOf(item.Name, config.Prefix);

                if (glob.IsMatch(relative))
                    files.Add(new FoundFile(item.Name, relative, (long)(item.Size ?? 0), item.UpdatedDateTimeOffset?.UtcDateTime, item.ETag ?? item.Generation?.ToString()));

                if (files.Count >= 10_000)
                    break;
            }
        }
        catch (GoogleApiException ex)
        {
            throw new EventTriggerException(ex.HttpStatusCode == System.Net.HttpStatusCode.NotFound
                ? $"The bucket '{config.Bucket}' does not exist."
                : $"The bucket '{config.Bucket}' could not be listed: {ex.Error?.Message ?? ex.Message}");
        }

        return [.. files.OrderBy(f => f.ModifiedAt).ThenBy(f => f.Path, StringComparer.Ordinal)];
    }

    public async Task AfterAsync(FoundFile file, CancellationToken cancellationToken)
    {
        try
        {
            if (config.AfterProcessing == "move")
                await client.CopyObjectAsync(config.Bucket, file.Path, config.Bucket, CloudPaths.Target(config.MoveTo, file.RelativePath), cancellationToken: cancellationToken);

            if (config.AfterProcessing is "move" or "delete")
                await client.DeleteObjectAsync(config.Bucket, file.Path, cancellationToken: cancellationToken);
        }
        catch (GoogleApiException ex)
        {
            throw new EventTriggerException($"The run of '{file.Path}' was started, but the object could not be {(config.AfterProcessing == "move" ? "moved" : "deleted")}: {ex.Error?.Message ?? ex.Message}");
        }
    }

    public JsonObject ToEvent(FoundFile file) => CloudPaths.Event("gcs", config.Bucket, file);

    public ValueTask DisposeAsync()
    {
        client.Dispose();
        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Paths and events of object stores.
/// </summary>
internal static class CloudPaths
{
    /// <summary>The path of a key below the prefix, without a leading slash.</summary>
    public static string RelativeOf(string key, string prefix)
    {
        var relative = !string.IsNullOrEmpty(prefix) && key.StartsWith(prefix, StringComparison.Ordinal) ? key[prefix.Length..] : key;

        return relative.TrimStart('/');
    }

    /// <summary>Where a file is moved to.</summary>
    public static string Target(string moveTo, string relativePath) => moveTo.EndsWith('/') ? moveTo + relativePath : $"{moveTo}/{relativePath}";

    /// <summary>The event of an object.</summary>
    public static JsonObject Event(string protocol, string bucket, FoundFile file) => new()
    {
        ["protocol"] = protocol,
        ["bucket"] = bucket,
        ["path"] = file.Path,
        ["relativePath"] = file.RelativePath,
        ["name"] = file.Path[(file.Path.LastIndexOf('/') + 1)..],
        ["size"] = file.Size,
        ["modifiedAt"] = file.ModifiedAt,
        ["etag"] = file.ETag,
    };
}
