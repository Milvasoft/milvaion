using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Interfaces;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Renci.SshNet;
using Renci.SshNet.Common;
using System.Text;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Triggers.Sources;

/// <summary>
/// A file a file trigger found.
/// </summary>
/// <param name="Path">Full path, or key.</param>
/// <param name="RelativePath">Path below the directory or prefix, with <c>/</c>; what the pattern matches.</param>
/// <param name="Size">Size in bytes.</param>
/// <param name="ModifiedAt">When it was last written (UTC).</param>
/// <param name="ETag">ETag of an object.</param>
public sealed record FoundFile(string Path, string RelativePath, long Size, DateTime? ModifiedAt, string ETag)
{
    /// <summary>
    /// What makes the file the same file: its path, size and time, or ETag. A file written again is a new file.
    /// </summary>
    public string Key => EventTriggerExpressions.Key("file", $"{Path}|{Size}|{ModifiedAt?.Ticks}|{ETag}");
}

/// <summary>
/// A place files arrive in.
/// </summary>
public interface IFileTriggerSource : IAsyncDisposable
{
    /// <summary>
    /// The files that match the pattern, oldest first.
    /// </summary>
    Task<List<FoundFile>> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Deletes or moves a file whose run was created, as the settings say.
    /// </summary>
    Task AfterAsync(FoundFile file, CancellationToken cancellationToken);

    /// <summary>
    /// The event of a file.
    /// </summary>
    JsonObject ToEvent(FoundFile file);
}

/// <summary>
/// Opens the place of a file trigger.
/// </summary>
public sealed class FileSourceFactory(EventTriggerSecrets secrets, IOptions<EventTriggerOptions> options)
{
    /// <summary>
    /// Connects to the SFTP server or the bucket.
    /// </summary>
    /// <exception cref="EventTriggerException">It cannot.</exception>
    public async Task<IFileTriggerSource> OpenAsync(WorkflowTrigger trigger, FileTriggerConfig config, CancellationToken cancellationToken)
    {
        if (!GlobPattern.TryCreate(config.Pattern, out var glob))
            throw new EventTriggerException("The file pattern is not valid.");

        var allowPrivate = options.Value.AllowPrivateAddresses;

        if (config.Protocol == "azureBlob")
            return await AzureBlobFileSource.OpenAsync(config, await secrets.GetAsync(trigger, config.ConnectionSecret, cancellationToken), glob, allowPrivate, cancellationToken);

        if (config.Protocol == "gcs")
            return await GcsFileSource.OpenAsync(config, await secrets.GetAsync(trigger, config.ConnectionSecret, cancellationToken), glob, allowPrivate, cancellationToken);

        if (config.Protocol == "s3")
        {
            var secretKey = await secrets.GetAsync(trigger, config.SecretKeySecret, cancellationToken);

            var s3Config = new AmazonS3Config
            {
                ForcePathStyle = config.ForcePathStyle,
                HttpClientFactory = new GuardedAwsHttpClientFactory(allowPrivate),
                Timeout = TimeSpan.FromSeconds(60),
            };

            if (config.ServiceUrl != null)
            {
                await TriggerNetwork.ResolveAsync(new Uri(config.ServiceUrl).Host, allowPrivate, cancellationToken);

                s3Config.ServiceURL = config.ServiceUrl;
                s3Config.AuthenticationRegion = config.Region;
            }
            else
            {
                s3Config.RegionEndpoint = RegionEndpoint.GetBySystemName(config.Region);
            }

            return new S3FileSource(new AmazonS3Client(new BasicAWSCredentials(config.AccessKeyId, secretKey), s3Config), config, glob);
        }

        var addresses = await TriggerNetwork.ResolveAsync(config.Host, allowPrivate, cancellationToken);

        var methods = new List<AuthenticationMethod>();

        if (config.PrivateKeySecret != null)
        {
            var key = await secrets.GetAsync(trigger, config.PrivateKeySecret, cancellationToken);

            try
            {
                methods.Add(new PrivateKeyAuthenticationMethod(config.Username, new PrivateKeyFile(new MemoryStream(Encoding.UTF8.GetBytes(key)))));
            }
            catch (Exception ex) when (ex is SshException or ArgumentException or InvalidOperationException)
            {
                throw new EventTriggerException("The private key cannot be read. It must be an OpenSSH or PEM key without a passphrase.");
            }
        }

        if (config.PasswordSecret != null)
            methods.Add(new PasswordAuthenticationMethod(config.Username, await secrets.GetAsync(trigger, config.PasswordSecret, cancellationToken)));

        // Connected to the address that was checked, not to the name again.
        var client = new SftpClient(new ConnectionInfo(addresses[0].ToString(), config.Port, config.Username, [.. methods]) { Timeout = TimeSpan.FromSeconds(30) })
        {
            OperationTimeout = TimeSpan.FromSeconds(60)
        };

        try
        {
            await client.ConnectAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            client.Dispose();

            throw new EventTriggerException(ex is SshAuthenticationException ? "The SFTP server refused the user name, password or key." : $"The SFTP server cannot be reached: {ex.Message}");
        }

        return new SftpFileSource(client, config, glob);
    }
}

/// <summary>
/// Files of a directory of an SFTP server (SSH.NET).
/// </summary>
internal sealed class SftpFileSource(SftpClient client, FileTriggerConfig config, GlobPattern glob) : IFileTriggerSource
{
    public async Task<List<FoundFile>> ListAsync(CancellationToken cancellationToken)
    {
        var root = config.Path.TrimEnd('/');
        var files = new List<FoundFile>();
        var directories = new Queue<string>([root.Length == 0 ? "/" : root]);

        try
        {
            while (directories.Count > 0 && files.Count < 10_000)
            {
                var directory = directories.Dequeue();

                await foreach (var entry in client.ListDirectoryAsync(directory, cancellationToken))
                {
                    if (entry.Name is "." or "..")
                        continue;

                    if (entry.IsDirectory)
                    {
                        if (config.Recursive)
                            directories.Enqueue(entry.FullName);

                        continue;
                    }

                    if (!entry.IsRegularFile)
                        continue;

                    var relative = entry.FullName.Length > root.Length ? entry.FullName[(root.Length + 1)..] : entry.Name;

                    if (glob.IsMatch(relative))
                        files.Add(new FoundFile(entry.FullName, relative, entry.Length, entry.LastWriteTimeUtc, null));
                }
            }
        }
        catch (SftpPathNotFoundException)
        {
            throw new EventTriggerException($"The directory '{config.Path}' does not exist on the SFTP server.");
        }
        catch (SftpPermissionDeniedException)
        {
            throw new EventTriggerException($"The directory '{config.Path}' may not be read.");
        }

        return [.. files.OrderBy(f => f.ModifiedAt).ThenBy(f => f.Path, StringComparer.Ordinal)];
    }

    public async Task AfterAsync(FoundFile file, CancellationToken cancellationToken)
    {
        try
        {
            switch (config.AfterProcessing)
            {
                case "delete":
                    await client.DeleteFileAsync(file.Path, cancellationToken);
                    break;

                case "move":
                    await client.RenameFileAsync(file.Path, $"{config.MoveTo.TrimEnd('/')}/{file.RelativePath}", cancellationToken);
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new EventTriggerException($"The run of '{file.Path}' was started, but the file could not be {(config.AfterProcessing == "move" ? "moved" : "deleted")}: {ex.Message}");
        }
    }

    public JsonObject ToEvent(FoundFile file) => new()
    {
        ["protocol"] = "sftp",
        ["host"] = config.Host,
        ["path"] = file.Path,
        ["relativePath"] = file.RelativePath,
        ["name"] = System.IO.Path.GetFileName(file.Path),
        ["size"] = file.Size,
        ["modifiedAt"] = file.ModifiedAt,
    };

    public ValueTask DisposeAsync()
    {
        try
        {
            if (client.IsConnected)
                client.Disconnect();
        }
        catch (Exception)
        {
            // Closing only.
        }

        client.Dispose();

        return ValueTask.CompletedTask;
    }
}

/// <summary>
/// Objects below a prefix of an S3 compatible bucket.
/// </summary>
internal sealed class S3FileSource(AmazonS3Client client, FileTriggerConfig config, GlobPattern glob) : IFileTriggerSource
{
    public async Task<List<FoundFile>> ListAsync(CancellationToken cancellationToken)
    {
        var files = new List<FoundFile>();
        var request = new ListObjectsV2Request
        {
            BucketName = config.Bucket,
            Prefix = config.Prefix,
            Delimiter = config.Recursive ? null : "/",
        };

        try
        {
            do
            {
                var response = await client.ListObjectsV2Async(request, cancellationToken);

                foreach (var item in response.S3Objects ?? [])
                {
                    if (item.Key.EndsWith('/'))
                        continue;

                    var relative = RelativeOf(item.Key);

                    if (glob.IsMatch(relative))
                        files.Add(new FoundFile(item.Key, relative, item.Size ?? 0, item.LastModified?.ToUniversalTime(), item.ETag?.Trim('"')));
                }

                request.ContinuationToken = response.IsTruncated == true ? response.NextContinuationToken : null;
            }
            while (request.ContinuationToken != null && files.Count < 10_000);
        }
        catch (AmazonS3Exception ex)
        {
            throw new EventTriggerException($"The bucket '{config.Bucket}' could not be listed: {ex.ErrorCode ?? ex.Message}");
        }
        catch (AmazonServiceException ex)
        {
            throw new EventTriggerException($"The bucket '{config.Bucket}' could not be reached: {ex.Message}");
        }

        return [.. files.OrderBy(f => f.ModifiedAt).ThenBy(f => f.Path, StringComparer.Ordinal)];
    }

    public async Task AfterAsync(FoundFile file, CancellationToken cancellationToken)
    {
        try
        {
            if (config.AfterProcessing == "move")
            {
                var target = config.MoveTo.EndsWith('/') ? config.MoveTo + file.RelativePath : $"{config.MoveTo}/{file.RelativePath}";

                await client.CopyObjectAsync(new CopyObjectRequest { SourceBucket = config.Bucket, SourceKey = file.Path, DestinationBucket = config.Bucket, DestinationKey = target }, cancellationToken);
            }

            if (config.AfterProcessing is "move" or "delete")
                await client.DeleteObjectAsync(config.Bucket, file.Path, cancellationToken);
        }
        catch (AmazonServiceException ex)
        {
            throw new EventTriggerException($"The run of '{file.Path}' was started, but the object could not be {(config.AfterProcessing == "move" ? "moved" : "deleted")}: {ex.Message}");
        }
    }

    public JsonObject ToEvent(FoundFile file) => new()
    {
        ["protocol"] = "s3",
        ["bucket"] = config.Bucket,
        ["path"] = file.Path,
        ["relativePath"] = file.RelativePath,
        ["name"] = file.Path[(file.Path.LastIndexOf('/') + 1)..],
        ["size"] = file.Size,
        ["modifiedAt"] = file.ModifiedAt,
        ["etag"] = file.ETag,
    };

    public ValueTask DisposeAsync()
    {
        client.Dispose();
        return ValueTask.CompletedTask;
    }

    private string RelativeOf(string key)
    {
        var relative = key.StartsWith(config.Prefix, StringComparison.Ordinal) ? key[config.Prefix.Length..] : key;

        return relative.TrimStart('/');
    }
}
