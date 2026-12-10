using FileTransferWorker.Options;
using FileTransferWorker.Services;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace FileTransferWorker.Jobs;

/// <summary>
/// Packs workspace files into a zip, tar or tar.gz archive, or gzips them one by one (Kestra compress.ArchiveCompress / FileCompress).
/// </summary>
public class ArchiveCompressJob(IOptions<FileTransferWorkerOptions> options) : IAsyncJobWithResult<ArchiveCompressJobData, FileJobResult>
{
    public async Task<FileJobResult> ExecuteAsync(IJobContext context)
    {
        await using var scope = await JobScope<ArchiveCompressJobData>.OpenAsync(context, options.Value);
        var data = scope.Data;
        var ct = scope.CancellationToken;
        var workspace = scope.Workspace;
        var result = scope.NewResult(workspace);

        if (data.Format == ArchiveFormat.Auto)
            throw new PermanentJobException("Choose a format to compress to: Zip, TarGz, Tar or Gzip.");

        var outputPath = string.IsNullOrWhiteSpace(data.OutputPath) ? null : FileOperations.Resolve(workspace, data.OutputPath);

        if (data.Format != ArchiveFormat.Gzip && outputPath == null)
            throw new PermanentJobException("OutputPath (the archive to write, e.g. out/export.zip) is required.");

        var selection = await FileOperations.SelectAsync(workspace, FileOperations.Resolve(workspace, data.SourcePath), data.Pattern, data.Recursive, false, scope.Options.MaxListEntries, ct);

        // Never pack the archive into itself
        var files = selection.Files.Where(f => f.Entry.Path != outputPath).ToList();

        FileOperations.EnsureWithinLimit(selection with { Files = files }, scope.Options);

        if (files.Count == 0)
            throw new PermanentJobException("No file matches; nothing to compress.");

        if (data.Format == ArchiveFormat.Gzip)
        {
            foreach (var file in files)
            {
                ct.ThrowIfCancellationRequested();

                var target = outputPath == null
                    ? file.Entry.Path + ".gz"
                    : RemotePath.Combine(outputPath, file.RelativePath + ".gz");

                if (!data.Overwrite && await workspace.GetEntryAsync(target, ct) != null)
                    throw new PermanentJobException($"'{FileOperations.ToResultPath(workspace, target)}' exists and Overwrite is off.");

                await ArchiveService.GzipFileAsync(workspace.ToFullPath(file.Entry.Path), workspace.ToFullPath(target), data.CompressionLevel, ct);

                result.Files.Add(FileOperations.ToResult(workspace, await workspace.GetEntryAsync(target, ct), FileOperations.ToResultPath(workspace, file.Entry.Path)));
            }
        }
        else
        {
            if (!data.Overwrite && await workspace.GetEntryAsync(outputPath, ct) != null)
                throw new PermanentJobException($"'{data.OutputPath}' exists and Overwrite is off.");

            var inputs = files.Select(f => new ArchiveInput(workspace.ToFullPath(f.Entry.Path), f.RelativePath)).ToList();

            await ArchiveService.CreateAsync(data.Format, workspace.ToFullPath(outputPath), inputs, data.CompressionLevel, ct);

            result.Files.Add(FileOperations.ToResult(workspace, await workspace.GetEntryAsync(outputPath, ct)));
        }

        context.LogInformation($"{files.Count} file(s) compressed ({data.Format}) into {string.Join(", ", result.Files.Take(5).Select(f => f.Path))}{(result.Files.Count > 5 ? ", ..." : "")}");

        if (data.DeleteSources)
        {
            foreach (var file in files)
            {
                await workspace.DeleteFileAsync(file.Entry.Path, ct);
                result.Deleted.Add(FileOperations.ToResultPath(workspace, file.Entry.Path));
            }
        }

        return FileOperations.Complete(result);
    }
}

/// <summary>
/// Unpacks a zip, tar, tar.gz or gzip file in the workspace (Kestra compress.ArchiveDecompress / FileDecompress).
/// </summary>
public class ArchiveDecompressJob(IOptions<FileTransferWorkerOptions> options) : IAsyncJobWithResult<ArchiveDecompressJobData, FileJobResult>
{
    public async Task<FileJobResult> ExecuteAsync(IJobContext context)
    {
        await using var scope = await JobScope<ArchiveDecompressJobData>.OpenAsync(context, options.Value);
        var data = scope.Data;
        var ct = scope.CancellationToken;
        var workspace = scope.Workspace;
        var result = scope.NewResult(workspace);

        if (data.Overwrite is not (OverwritePolicy.Overwrite or OverwritePolicy.Skip or OverwritePolicy.Fail))
            throw new PermanentJobException("Decompressing supports Overwrite, Skip or Fail.");

        if (string.IsNullOrWhiteSpace(data.Path))
            throw new PermanentJobException("Path is required.");

        var archivePath = FileOperations.Resolve(workspace, data.Path);
        var archive = await workspace.GetEntryAsync(archivePath, ct);

        if (archive == null || archive.IsDirectory)
            throw new PermanentJobException($"'{data.Path}' is not a file in the workspace.");

        var outputDirectory = string.IsNullOrWhiteSpace(data.OutputPath) ? RemotePath.GetParent(archivePath) : FileOperations.Resolve(workspace, data.OutputPath);

        var written = await ArchiveService.ExtractAsync(workspace.ToFullPath(archivePath),
                                                        data.Format,
                                                        workspace.ToFullPath(outputDirectory),
                                                        data.Overwrite,
                                                        new ExtractionLimits(scope.Options.MaxExtractedBytes, scope.Options.MaxArchiveEntries),
                                                        (name, reason) =>
                                                        {
                                                            result.Skipped.Add(new SkippedFile { Path = name, Reason = reason });
                                                            context.LogWarning($"Skipped archive entry {name}: {reason}");
                                                        },
                                                        ct);

        foreach (var full in written)
        {
            var path = workspace.ToEndpointPath(full);

            result.Files.Add(FileOperations.ToResult(workspace, await workspace.GetEntryAsync(path, ct), FileOperations.ToResultPath(workspace, archivePath)));
        }

        context.LogInformation($"{written.Count} file(s) unpacked into {(FileOperations.ToResultPath(workspace, outputDirectory) is { Length: > 0 } p ? p : "the workspace root")}");

        if (data.DeleteArchive)
        {
            await workspace.DeleteFileAsync(archivePath, ct);
            result.Deleted.Add(FileOperations.ToResultPath(workspace, archivePath));
        }

        return FileOperations.Complete(result);
    }
}
