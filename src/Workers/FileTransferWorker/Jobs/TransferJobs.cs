using FileTransferWorker.Options;
using FileTransferWorker.Services;
using FileTransferWorker.Services.Endpoints;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace FileTransferWorker.Jobs;

/// <summary>
/// Lists files of an endpoint or the workspace (Kestra fs.*.List).
/// </summary>
public class FileListJob(IOptions<FileTransferWorkerOptions> options) : IAsyncJobWithResult<FileListJobData, FileJobResult>
{
    public async Task<FileJobResult> ExecuteAsync(IJobContext context)
    {
        await using var scope = await JobScope<FileListJobData>.OpenAsync(context, options.Value);
        var data = scope.Data;
        var endpoint = await scope.OpenEndpointAsync(data.Endpoint);

        var selection = await FileOperations.SelectAsync(endpoint, FileOperations.Resolve(endpoint, data.Path), data.Pattern, data.Recursive, data.IncludeDirectories, scope.Options.MaxListEntries, scope.CancellationToken);

        var result = scope.NewResult(endpoint);

        result.Files.AddRange(selection.Files.Select(f => FileOperations.ToResult(endpoint, f.Entry)));
        result.Truncated = selection.Truncated;

        if (selection.Truncated)
            context.LogWarning($"Listing stopped after {scope.Options.MaxListEntries} entries (FileTransferWorker:MaxListEntries).");

        context.LogInformation($"{result.Files.Count} entr{(result.Files.Count == 1 ? "y" : "ies")} found in {FileOperations.ToResultPath(endpoint, selection.Root)}");

        if (data.FailIfEmpty && result.Files.Count == 0)
            throw new PermanentJobException("No file matches.");

        return FileOperations.Complete(result);
    }
}

/// <summary>
/// Downloads files from an endpoint into the workspace (Kestra fs.*.Download / Downloads).
/// </summary>
public class FileDownloadJob(IOptions<FileTransferWorkerOptions> options) : IAsyncJobWithResult<FileDownloadJobData, FileJobResult>
{
    public async Task<FileJobResult> ExecuteAsync(IJobContext context)
    {
        await using var scope = await JobScope<FileDownloadJobData>.OpenAsync(context, options.Value);
        var data = scope.Data;

        if (data.Endpoint == null)
            throw new PermanentJobException("Endpoint is required.");

        var source = await scope.OpenEndpointAsync(data.Endpoint);

        return await TransferJob.RunAsync(scope, source, data.RemotePath, scope.Workspace, data.LocalPath);
    }
}

/// <summary>
/// Uploads workspace files to an endpoint (Kestra fs.*.Upload / Uploads).
/// </summary>
public class FileUploadJob(IOptions<FileTransferWorkerOptions> options) : IAsyncJobWithResult<FileUploadJobData, FileJobResult>
{
    public async Task<FileJobResult> ExecuteAsync(IJobContext context)
    {
        await using var scope = await JobScope<FileUploadJobData>.OpenAsync(context, options.Value);
        var data = scope.Data;

        if (data.Endpoint == null)
            throw new PermanentJobException("Endpoint is required.");

        var target = await scope.OpenEndpointAsync(data.Endpoint);

        return await TransferJob.RunAsync(scope, scope.Workspace, data.LocalPath, target, data.RemotePath);
    }
}

/// <summary>
/// Copies files between two endpoints, for example SFTP to SMB, optionally deleting the sources (sync or move between servers).
/// </summary>
public class FileCopyJob(IOptions<FileTransferWorkerOptions> options) : IAsyncJobWithResult<FileCopyJobData, FileJobResult>
{
    public async Task<FileJobResult> ExecuteAsync(IJobContext context)
    {
        await using var scope = await JobScope<FileCopyJobData>.OpenAsync(context, options.Value);
        var data = scope.Data;

        if (data.Source == null || data.Target == null)
            throw new PermanentJobException("Source and Target are required.");

        var source = await scope.OpenEndpointAsync(data.Source);
        var target = await scope.OpenEndpointAsync(data.Target);

        return await TransferJob.RunAsync(scope, source, data.SourcePath, target, data.TargetPath);
    }
}

/// <summary>
/// The shared part of download, upload and copy.
/// </summary>
internal static class TransferJob
{
    public static async Task<FileJobResult> RunAsync<TData>(JobScope<TData> scope, IFileEndpoint source, string sourcePath, IFileEndpoint target, string targetPath)
        where TData : TransferJobDataBase
    {
        var data = scope.Data;

        if (string.IsNullOrWhiteSpace(sourcePath) && !source.IsLocal)
            throw new PermanentJobException("The source path is required.");

        var selection = await FileOperations.SelectAsync(source, FileOperations.Resolve(source, sourcePath), data.Pattern, data.Recursive, false, scope.Options.MaxListEntries, scope.CancellationToken);

        FileOperations.EnsureWithinLimit(selection, scope.Options);

        if (selection.Files.Count == 0)
        {
            scope.Context.LogWarning("No file matches.");

            if (data.FailIfEmpty)
                throw new PermanentJobException("No file matches.");
        }
        else
        {
            scope.Context.LogInformation($"{selection.Files.Count} file(s) selected on {source.Location}");
        }

        var result = await FileOperations.TransferAsync(source, selection, target, FileOperations.Resolve(target, targetPath), data, scope.Workspace, scope.WorkspaceId, scope.Options, scope.Context);

        scope.Context.LogInformation($"{result.Count} file(s) ({result.TotalBytes} bytes) written to {target.Location}, {result.Skipped.Count} skipped{(result.Deleted.Count > 0 ? $", {result.Deleted.Count} source file(s) deleted" : "")}");

        return result;
    }
}

/// <summary>
/// Moves or renames files on one endpoint (Kestra fs.*.Move).
/// </summary>
public class FileMoveJob(IOptions<FileTransferWorkerOptions> options) : IAsyncJobWithResult<FileMoveJobData, FileJobResult>
{
    public async Task<FileJobResult> ExecuteAsync(IJobContext context)
    {
        await using var scope = await JobScope<FileMoveJobData>.OpenAsync(context, options.Value);
        var data = scope.Data;
        var ct = scope.CancellationToken;
        var endpoint = await scope.OpenEndpointAsync(data.Endpoint);
        var result = scope.NewResult(endpoint);

        if (string.IsNullOrWhiteSpace(data.From) || string.IsNullOrWhiteSpace(data.To))
            throw new PermanentJobException("From and To are required.");

        var from = FileOperations.Resolve(endpoint, data.From);
        var to = FileOperations.Resolve(endpoint, data.To);
        var moves = new List<(RemoteEntry Source, string Target)>();

        if (string.IsNullOrWhiteSpace(data.Pattern))
        {
            var source = await endpoint.GetEntryAsync(from, ct) ?? throw new PermanentJobException($"'{data.From}' does not exist on {endpoint.Location}.");
            var existing = await endpoint.GetEntryAsync(to, ct);

            // Into a folder: one named with a trailing slash, or one that exists
            if (RemotePath.EndsWithSeparator(data.To) || existing?.IsDirectory == true)
            {
                to = RemotePath.Combine(to, source.Name);
                existing = await endpoint.GetEntryAsync(to, ct);
            }

            if (from == to)
                throw new PermanentJobException("From and To name the same path.");

            if (source.IsDirectory && to.StartsWith(from + "/", StringComparison.Ordinal))
                throw new PermanentJobException("A folder cannot be moved into itself.");

            if (!Decide(data.Overwrite, source, existing, endpoint, result))
                return FileOperations.Complete(result);

            moves.Add((source, to));
        }
        else
        {
            var selection = await FileOperations.SelectAsync(endpoint, from, data.Pattern, data.Recursive, false, scope.Options.MaxListEntries, ct);

            if (selection.RootIsFile)
                throw new PermanentJobException("With a Pattern, From must be a folder.");

            FileOperations.EnsureWithinLimit(selection, scope.Options);

            foreach (var file in selection.Files)
            {
                var target = RemotePath.Combine(to, file.RelativePath);

                if (Decide(data.Overwrite, file.Entry, await endpoint.GetEntryAsync(target, ct), endpoint, result))
                    moves.Add((file.Entry, target));
            }
        }

        foreach (var (source, target) in moves)
        {
            ct.ThrowIfCancellationRequested();

            var parent = RemotePath.GetParent(target);

            if (await endpoint.GetEntryAsync(parent, ct) == null)
                await endpoint.CreateDirectoryAsync(parent, ct);

            await endpoint.MoveAsync(source.Path, target, data.Overwrite != OverwritePolicy.Fail, ct);

            var moved = await endpoint.GetEntryAsync(target, ct) ?? source with { Path = target, Name = RemotePath.GetFileName(target) };

            result.Files.Add(FileOperations.ToResult(endpoint, moved, FileOperations.ToResultPath(endpoint, source.Path)));

            context.LogInformation($"Moved {FileOperations.ToResultPath(endpoint, source.Path)} -> {FileOperations.ToResultPath(endpoint, target)}");
        }

        return FileOperations.Complete(result);
    }

    private static bool Decide(OverwritePolicy policy, RemoteEntry source, RemoteEntry existing, IFileEndpoint endpoint, FileJobResult result)
    {
        if (existing != null && source.IsDirectory)
            throw new PermanentJobException($"'{FileOperations.ToResultPath(endpoint, existing.Path)}' exists; a folder is never moved over something.");

        switch (OverwriteDecider.Decide(policy, source, existing, out var reason))
        {
            case TransferDecision.Fail:
                throw new PermanentJobException($"Cannot move to '{FileOperations.ToResultPath(endpoint, existing!.Path)}': {reason}");

            case TransferDecision.Skip:
                result.Skipped.Add(new SkippedFile { Path = FileOperations.ToResultPath(endpoint, source.Path), Reason = reason });
                return false;

            default:
                return true;
        }
    }
}

/// <summary>
/// Deletes files, or a folder with its content, on an endpoint (Kestra fs.*.Delete).
/// </summary>
public class FileDeleteJob(IOptions<FileTransferWorkerOptions> options) : IAsyncJobWithResult<FileDeleteJobData, FileJobResult>
{
    public async Task<FileJobResult> ExecuteAsync(IJobContext context)
    {
        await using var scope = await JobScope<FileDeleteJobData>.OpenAsync(context, options.Value);
        var data = scope.Data;
        var ct = scope.CancellationToken;
        var endpoint = await scope.OpenEndpointAsync(data.Endpoint);
        var result = scope.NewResult(endpoint);

        if (string.IsNullOrWhiteSpace(data.Path))
            throw new PermanentJobException("Path is required.");

        var path = FileOperations.Resolve(endpoint, data.Path);
        var entry = await endpoint.GetEntryAsync(path, ct);

        if (entry == null)
        {
            if (data.ErrorOnMissing)
                throw new PermanentJobException($"'{data.Path}' does not exist on {endpoint.Location}.");

            context.LogInformation($"'{data.Path}' does not exist; nothing to delete.");

            return FileOperations.Complete(result);
        }

        if (!entry.IsDirectory)
        {
            await endpoint.DeleteFileAsync(path, ct);
            result.Files.Add(FileOperations.ToResult(endpoint, entry));
            context.LogInformation($"Deleted {FileOperations.ToResultPath(endpoint, path)}");

            return FileOperations.Complete(result);
        }

        if (string.IsNullOrWhiteSpace(data.Pattern) && !data.DeleteDirectory)
            throw new PermanentJobException($"'{data.Path}' is a folder. Give a Pattern to delete files in it, or set DeleteDirectory to delete it with its content.");

        var deleteAll = string.IsNullOrWhiteSpace(data.Pattern);

        if (deleteAll && path == endpoint.BasePath)
            throw new PermanentJobException("The base path itself cannot be deleted.");

        var selection = await FileOperations.SelectAsync(endpoint, path, data.Pattern, deleteAll || data.Recursive, deleteAll, scope.Options.MaxListEntries, ct);

        FileOperations.EnsureWithinLimit(selection, scope.Options);

        // Files first, then folders from the deepest, so each folder is empty when its turn comes
        foreach (var file in selection.Files.Where(f => !f.Entry.IsDirectory))
        {
            ct.ThrowIfCancellationRequested();

            await endpoint.DeleteFileAsync(file.Entry.Path, ct);
            result.Files.Add(FileOperations.ToResult(endpoint, file.Entry));
        }

        if (deleteAll)
        {
            foreach (var folder in selection.Files.Where(f => f.Entry.IsDirectory).OrderByDescending(f => f.Entry.Path.Count(c => c == '/')))
                await endpoint.DeleteDirectoryAsync(folder.Entry.Path, ct);

            await endpoint.DeleteDirectoryAsync(path, ct);
            result.Files.Add(FileOperations.ToResult(endpoint, entry));
        }

        context.LogInformation($"Deleted {result.Files.Count} entr{(result.Files.Count == 1 ? "y" : "ies")} in {FileOperations.ToResultPath(endpoint, path)}");

        return FileOperations.Complete(result);
    }
}
