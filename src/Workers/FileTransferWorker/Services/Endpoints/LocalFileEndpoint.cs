using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace FileTransferWorker.Services.Endpoints;

/// <summary>
/// A folder on the worker's disk (the job's workspace). Paths cannot leave it, also not through links.
/// </summary>
public sealed class LocalFileEndpoint(string rootDirectory) : IFileEndpoint
{
    private readonly string _root = Path.GetFullPath(rootDirectory);

    /// <inheritdoc/>
    public string Location => "workspace";

    /// <inheritdoc/>
    public bool IsLocal => true;

    /// <inheritdoc/>
    public string BasePath => "/";

    /// <summary>
    /// The folder on disk.
    /// </summary>
    public string RootDirectory => _root;

    /// <inheritdoc/>
    public Task ConnectAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_root);

        return Task.CompletedTask;
    }

    /// <summary>
    /// The full disk path of an endpoint path.
    /// </summary>
    /// <exception cref="PermanentJobException">The path leaves the root or passes through a link.</exception>
    public string ToFullPath(string path)
    {
        var normalized = RemotePath.Normalize(path);
        var segments = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = _root;

        foreach (var segment in segments)
        {
            current = Path.Combine(current, segment);

            // A link inside the workspace (for example from a decompressed archive) could point anywhere
            var info = new FileInfo(current);

            if (info.Exists ? info.LinkTarget != null : Directory.Exists(current) && new DirectoryInfo(current).LinkTarget != null)
                throw new PermanentJobException($"Path '{path}' passes through a link, which the workspace does not follow.");
        }

        var full = Path.GetFullPath(current);
        var rootWithSeparator = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;

        if (!string.Equals(full, _root, StringComparison.Ordinal) && !full.StartsWith(rootWithSeparator, StringComparison.Ordinal))
            throw new PermanentJobException($"Path '{path}' leaves the workspace.");

        return full;
    }

    /// <summary>
    /// The endpoint path of a full disk path inside the root.
    /// </summary>
    public string ToEndpointPath(string fullPath)
    {
        var relative = Path.GetRelativePath(_root, Path.GetFullPath(fullPath));

        return relative == "." ? "/" : RemotePath.Normalize(relative);
    }

    /// <inheritdoc/>
    public Task<RemoteEntry> GetEntryAsync(string path, CancellationToken cancellationToken)
    {
        var full = ToFullPath(path);
        var normalized = RemotePath.Normalize(path);

        if (File.Exists(full))
        {
            var file = new FileInfo(full);

            return Task.FromResult(new RemoteEntry(file.Name, normalized, false, file.Length, file.LastWriteTimeUtc));
        }

        if (Directory.Exists(full))
        {
            var directory = new DirectoryInfo(full);

            return Task.FromResult(new RemoteEntry(normalized == "/" ? "" : directory.Name, normalized, true, 0, directory.LastWriteTimeUtc));
        }

        return Task.FromResult<RemoteEntry>(null);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<RemoteEntry>> ListAsync(string directory, CancellationToken cancellationToken)
    {
        var full = ToFullPath(directory);
        var parent = RemotePath.Normalize(directory);
        var entries = new List<RemoteEntry>();

        foreach (var info in new DirectoryInfo(full).EnumerateFileSystemInfos())
        {
            // Links are not listed, so nothing below them is reached
            if (info.LinkTarget != null)
                continue;

            // Files being written by a running job
            if (IsTemporaryName(info.Name))
                continue;

            var path = parent == "/" ? "/" + info.Name : parent + "/" + info.Name;

            entries.Add(info is FileInfo file
                ? new RemoteEntry(file.Name, path, false, file.Length, file.LastWriteTimeUtc)
                : new RemoteEntry(info.Name, path, true, 0, info.LastWriteTimeUtc));
        }

        return Task.FromResult<IReadOnlyList<RemoteEntry>>(entries);
    }

    /// <inheritdoc/>
    public async Task DownloadAsync(string path, Stream destination, CancellationToken cancellationToken)
    {
        await using var source = new FileStream(ToFullPath(path), FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);

        await source.CopyToAsync(destination, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task UploadAsync(Stream source, string path, CancellationToken cancellationToken)
    {
        var full = ToFullPath(path);

        // Written next to the target and renamed, so a reader never sees half a file
        var temporary = Path.Combine(Path.GetDirectoryName(full)!, "." + Path.GetFileName(full) + "." + Guid.NewGuid().ToString("N")[..8] + ".part");

        try
        {
            await using (var target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                await source.CopyToAsync(target, cancellationToken);

            File.Move(temporary, full, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    /// <inheritdoc/>
    public Task MoveAsync(string from, string to, bool overwrite, CancellationToken cancellationToken)
    {
        var source = ToFullPath(from);
        var target = ToFullPath(to);

        if (Directory.Exists(source))
            Directory.Move(source, target);
        else
            File.Move(source, target, overwrite);

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task DeleteFileAsync(string path, CancellationToken cancellationToken)
    {
        File.Delete(ToFullPath(path));

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task DeleteDirectoryAsync(string path, CancellationToken cancellationToken)
    {
        var full = ToFullPath(path);

        if (string.Equals(full, _root, StringComparison.Ordinal))
            throw new PermanentJobException("The workspace root cannot be deleted.");

        Directory.Delete(full, recursive: false);

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(ToFullPath(path));

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task TrySetModifiedAsync(string path, DateTimeOffset modified, CancellationToken cancellationToken)
    {
        var full = ToFullPath(path);

        if (File.Exists(full))
            File.SetLastWriteTimeUtc(full, modified.UtcDateTime);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Whether a name is one of the temporary files this worker writes before renaming them (<c>name.1a2b3c4d.part</c>,
    /// <c>.name.1a2b3c4d.part</c>, <c>.transfer-....part</c>).
    /// </summary>
    public static bool IsTemporaryName(string name)
        => System.Text.RegularExpressions.Regex.IsMatch(name, @"(^\.transfer-[0-9a-f]{32}\.part$)|(\.[0-9a-f]{8}\.part$)", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <inheritdoc/>
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
