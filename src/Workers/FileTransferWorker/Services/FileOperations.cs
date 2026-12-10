using FileTransferWorker.Jobs;
using FileTransferWorker.Options;
using FileTransferWorker.Services.Endpoints;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace FileTransferWorker.Services;

/// <summary>
/// A selected file and its path below the folder it was selected from.
/// </summary>
public sealed record SelectedFile(RemoteEntry Entry, string RelativePath);

/// <summary>
/// What a selection found.
/// </summary>
public sealed record Selection(string Root, bool RootIsFile, List<SelectedFile> Files, bool Truncated);

/// <summary>
/// Opens endpoints, selects files and copies them. Shared by the jobs of this worker.
/// </summary>
public static class FileOperations
{
    /// <summary>
    /// Creates and connects the endpoint of <paramref name="target"/>.
    /// </summary>
    public static async Task<IFileEndpoint> OpenAsync(EndpointTarget target, string workspaceRoot, FileTransferWorkerOptions options, IJobContext context)
    {
        EndpointResolver.EnsureHostKeyPolicy(target, options);

        IFileEndpoint endpoint = target.Protocol switch
        {
            FileProtocol.Local => new LocalFileEndpoint(workspaceRoot),
            FileProtocol.Sftp => new SftpFileEndpoint(target, options),
            FileProtocol.Ftp or FileProtocol.Ftps or FileProtocol.FtpsImplicit => new FtpFileEndpoint(target, options),
            FileProtocol.Smb => new SmbFileEndpoint(target, options),
            _ => throw new PermanentJobException($"Protocol {target.Protocol} is not supported.")
        };

        if (!endpoint.IsLocal)
            context.LogInformation($"Connecting to {endpoint.Location}{(target.ConnectionName != null ? $" (connection '{target.ConnectionName}')" : "")}");

        try
        {
            await endpoint.ConnectAsync(context.CancellationToken);
        }
        catch
        {
            await endpoint.DisposeAsync();
            throw;
        }

        if (endpoint is SftpFileEndpoint sftp && string.IsNullOrWhiteSpace(target.HostKeyFingerprint))
            context.LogWarning($"Host key of {target.Host} was accepted without a check ({sftp.ReceivedFingerprint}). Set HostKeyFingerprint to this value to pin it.");

        if (target.Protocol == FileProtocol.Ftp)
            context.LogWarning($"{target.Host} is reached over plain FTP: the password and the files travel unencrypted.");

        return endpoint;
    }

    /// <summary>
    /// The endpoint path of a job path: below the endpoint's base path.
    /// </summary>
    public static string Resolve(IFileEndpoint endpoint, string jobPath) => RemotePath.Combine(endpoint.BasePath, jobPath);

    /// <summary>
    /// The path to report for an endpoint path: relative to the base path, with a leading slash for remote endpoints.
    /// </summary>
    public static string ToResultPath(IFileEndpoint endpoint, string endpointPath)
    {
        var relative = RemotePath.GetRelative(endpoint.BasePath, endpointPath);

        return endpoint.IsLocal ? relative : "/" + relative;
    }

    /// <summary>
    /// The result entry of an endpoint entry.
    /// </summary>
    public static FileEntry ToResult(IFileEndpoint endpoint, RemoteEntry entry, string sourcePath = null) => new()
    {
        Name = entry.Name,
        Path = ToResultPath(endpoint, entry.Path),
        Size = entry.Size,
        Modified = entry.Modified,
        IsDirectory = entry.IsDirectory,
        SourcePath = sourcePath,
    };

    /// <summary>
    /// Selects the file at <paramref name="root"/>, or the files below it that match <paramref name="pattern"/>.
    /// </summary>
    /// <param name="endpoint">Endpoint to read.</param>
    /// <param name="root">Normalized endpoint path of a file or folder.</param>
    /// <param name="pattern">Glob; empty selects every file.</param>
    /// <param name="recursive">Whether to go into subfolders.</param>
    /// <param name="includeDirectories">Whether folders are selected too.</param>
    /// <param name="maxEntries">Most entries read before stopping.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <exception cref="PermanentJobException">Nothing exists at <paramref name="root"/>.</exception>
    public static async Task<Selection> SelectAsync(IFileEndpoint endpoint, string root, string pattern, bool recursive, bool includeDirectories, int maxEntries, CancellationToken cancellationToken)
    {
        var rootEntry = await endpoint.GetEntryAsync(root, cancellationToken)
                        ?? throw new PermanentJobException($"'{ToResultPath(endpoint, root)}' does not exist on {endpoint.Location}.");

        if (!rootEntry.IsDirectory)
            return new Selection(RemotePath.GetParent(root), true, [new SelectedFile(rootEntry, rootEntry.Name)], false);

        var matcher = new GlobMatcher(pattern);
        var files = new List<SelectedFile>();
        var pending = new Queue<string>([root]);
        var seen = 0;
        var truncated = false;

        while (pending.Count > 0 && !truncated)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var directory = pending.Dequeue();

            foreach (var entry in (await endpoint.ListAsync(directory, cancellationToken)).OrderBy(e => e.Name, StringComparer.Ordinal))
            {
                if (++seen > maxEntries)
                {
                    truncated = true;
                    break;
                }

                var relative = RemotePath.GetRelative(root, entry.Path);

                if (entry.IsDirectory)
                {
                    if (recursive)
                        pending.Enqueue(entry.Path);

                    if (includeDirectories && matcher.IsMatch(relative))
                        files.Add(new SelectedFile(entry, relative));

                    continue;
                }

                if (matcher.IsMatch(relative))
                    files.Add(new SelectedFile(entry, relative));
            }
        }

        return new Selection(root, false, files, truncated);
    }

    /// <summary>
    /// Fails when a selection is larger than the worker allows for one job.
    /// </summary>
    public static void EnsureWithinLimit(Selection selection, FileTransferWorkerOptions options)
    {
        if (selection.Truncated)
            throw new PermanentJobException($"More than {options.MaxListEntries} entries were found (FileTransferWorker:MaxListEntries). Narrow the path or the pattern.");

        if (selection.Files.Count > options.MaxFilesPerJob)
            throw new PermanentJobException($"{selection.Files.Count} files match; one job handles at most {options.MaxFilesPerJob} (FileTransferWorker:MaxFilesPerJob).");
    }

    /// <summary>
    /// Copies files from one endpoint to another, applying the overwrite policy. Every decision is made before the first
    /// byte is written, so a <see cref="OverwritePolicy.Fail"/> leaves nothing half done.
    /// </summary>
    public static async Task<FileJobResult> TransferAsync(IFileEndpoint source,
                                                          Selection selection,
                                                          IFileEndpoint target,
                                                          string targetDirectory,
                                                          TransferJobDataBase data,
                                                          LocalFileEndpoint workspace,
                                                          string workspaceId,
                                                          FileTransferWorkerOptions options,
                                                          IJobContext context)
    {
        var cancellationToken = context.CancellationToken;
        var result = new FileJobResult { WorkspaceId = workspaceId, Location = target.Location };
        var plan = new List<(SelectedFile File, string TargetPath)>();
        var targetNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var file in selection.Files)
        {
            if (options.MaxFileSizeBytes > 0 && file.Entry.Size > options.MaxFileSizeBytes)
                throw new PermanentJobException($"'{ToResultPath(source, file.Entry.Path)}' is {file.Entry.Size} bytes; this worker transfers at most {options.MaxFileSizeBytes} (FileTransferWorker:MaxFileSizeBytes).");

            var targetPath = RemotePath.Combine(targetDirectory, data.Flatten ? file.Entry.Name : file.RelativePath);

            if (!targetNames.Add(targetPath))
                throw new PermanentJobException($"Two files would be written to '{ToResultPath(target, targetPath)}'. Turn Flatten off or narrow the pattern.");

            var existing = await target.GetEntryAsync(targetPath, cancellationToken);

            switch (OverwriteDecider.Decide(data.Overwrite, file.Entry, existing, out var reason))
            {
                case TransferDecision.Fail:
                    throw new PermanentJobException($"Cannot write '{ToResultPath(target, targetPath)}': {reason}");

                case TransferDecision.Skip:
                    result.Skipped.Add(new SkippedFile { Path = ToResultPath(source, file.Entry.Path), Reason = reason });
                    break;

                default:
                    plan.Add((file, targetPath));
                    break;
            }
        }

        var createdDirectories = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (file, targetPath) in plan)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var parent = RemotePath.GetParent(targetPath);

            if (createdDirectories.Add(parent) && await target.GetEntryAsync(parent, cancellationToken) == null)
                await target.CreateDirectoryAsync(parent, cancellationToken);

            await CopyFileAsync(source, file.Entry.Path, target, targetPath, workspace, cancellationToken);

            if (file.Entry.Modified is { } modified)
                await target.TrySetModifiedAsync(targetPath, modified, cancellationToken);

            var written = await target.GetEntryAsync(targetPath, cancellationToken) ?? file.Entry with { Path = targetPath };

            result.Files.Add(ToResult(target, written with { Name = RemotePath.GetFileName(targetPath) }, ToResultPath(source, file.Entry.Path)));

            context.LogInformation($"{ToResultPath(source, file.Entry.Path)} -> {ToResultPath(target, targetPath)} ({written.Size} bytes)");

            if (data.DeleteSourceAfter)
            {
                await source.DeleteFileAsync(file.Entry.Path, cancellationToken);
                result.Deleted.Add(ToResultPath(source, file.Entry.Path));
            }
        }

        Complete(result);

        return result;
    }

    /// <summary>
    /// Copies one file. A remote-to-remote copy goes through a temporary file in the workspace.
    /// </summary>
    private static async Task CopyFileAsync(IFileEndpoint source, string sourcePath, IFileEndpoint target, string targetPath, LocalFileEndpoint workspace, CancellationToken cancellationToken)
    {
        if (source is LocalFileEndpoint localSource)
        {
            await using var stream = new FileStream(localSource.ToFullPath(sourcePath), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await target.UploadAsync(stream, targetPath, cancellationToken);

            return;
        }

        if (target is LocalFileEndpoint localTarget)
        {
            var full = localTarget.ToFullPath(targetPath);
            var temporary = Path.Combine(Path.GetDirectoryName(full)!, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N")[..8] + ".part");

            try
            {
                await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                    await source.DownloadAsync(sourcePath, stream, cancellationToken);

                File.Move(temporary, full, overwrite: true);
            }
            finally
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }

            return;
        }

        var buffer = Path.Combine(workspace.RootDirectory, ".transfer-" + Guid.NewGuid().ToString("N") + ".part");

        try
        {
            await using var stream = new FileStream(buffer, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous | FileOptions.DeleteOnClose);

            await source.DownloadAsync(sourcePath, stream, cancellationToken);

            stream.Position = 0;

            await target.UploadAsync(stream, targetPath, cancellationToken);
        }
        finally
        {
            if (File.Exists(buffer))
                File.Delete(buffer);
        }
    }

    /// <summary>
    /// Fills in the totals of a result.
    /// </summary>
    public static FileJobResult Complete(FileJobResult result)
    {
        result.Count = result.Files.Count;
        result.TotalBytes = result.Files.Sum(f => f.Size);

        return result;
    }
}
