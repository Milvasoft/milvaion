using Milvaion.Application.Interfaces.Files;
using System.Runtime.CompilerServices;

namespace Milvaion.Infrastructure.Services.Files;

/// <summary>
/// Keeps objects as files under a directory. Cannot presign: the API signs its own URLs and passes the bytes through.
/// Suits a single API instance or a directory every instance mounts (a shared volume).
/// </summary>
public sealed class LocalFileStore : IFileStore
{
    private const string _tempSuffix = ".uploading";

    private readonly string _root;

    /// <summary>
    /// Uses <paramref name="rootPath"/>, created when missing.
    /// </summary>
    public LocalFileStore(string rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
            throw new InvalidOperationException("FileStore:Local:RootPath is required.");

        _root = Path.GetFullPath(rootPath);

        if (!_root.EndsWith(Path.DirectorySeparatorChar))
            _root += Path.DirectorySeparatorChar;

        Directory.CreateDirectory(_root);
    }

    /// <summary>The directory, with a trailing separator.</summary>
    public string RootPath => _root;

    /// <inheritdoc/>
    public string Name => "Local";

    /// <inheritdoc/>
    public bool SupportsPresignedUrls => false;

    /// <inheritdoc/>
    public async Task PutAsync(string key, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        var path = PathOf(key);

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        // Written beside the target and moved over it, so a reader never sees half a file.
        var temp = path + "." + Guid.NewGuid().ToString("N") + _tempSuffix;

        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
                await content.CopyToAsync(file, cancellationToken);

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    /// <inheritdoc/>
    public Task<Stream> GetAsync(string key, CancellationToken cancellationToken = default)
    {
        var path = PathOf(key);

        if (!File.Exists(path))
            return Task.FromResult<Stream>(null);

        try
        {
            return Task.FromResult<Stream>(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan));
        }
        catch (FileNotFoundException)
        {
            return Task.FromResult<Stream>(null);
        }
        catch (DirectoryNotFoundException)
        {
            return Task.FromResult<Stream>(null);
        }
    }

    /// <inheritdoc/>
    public Task<FileObjectInfo> HeadAsync(string key, CancellationToken cancellationToken = default)
    {
        var info = new FileInfo(PathOf(key));

        return Task.FromResult(info.Exists ? new FileObjectInfo(key, info.Length, null, info.LastWriteTimeUtc) : null);
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<FileObjectInfo> ListAsync(string prefix, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        prefix ??= string.Empty;

        // The directory part of the prefix bounds the walk; the rest is matched on the key.
        var cut = prefix.LastIndexOf('/');
        var directory = cut < 0 ? _root : PathOf(prefix[..cut], allowRoot: true);

        if (!Directory.Exists(directory))
            yield break;

        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (path.EndsWith(_tempSuffix, StringComparison.Ordinal))
                continue;

            var key = path[_root.Length..].Replace(Path.DirectorySeparatorChar, '/');

            if (!key.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            var info = new FileInfo(path);

            if (info.Exists)
                yield return new FileObjectInfo(key, info.Length, null, info.LastWriteTimeUtc);
        }

        await Task.CompletedTask;
    }

    /// <inheritdoc/>
    public Task DeleteAsync(string key, CancellationToken cancellationToken = default)
    {
        var path = PathOf(key);

        TryDelete(path);

        // Empty directories left behind (fileId/, scope/ ...) go too, up to the root.
        var directory = Path.GetDirectoryName(path);

        while (directory != null && directory.Length > _root.Length && directory.StartsWith(_root, StringComparison.Ordinal))
        {
            try
            {
                if (Directory.EnumerateFileSystemEntries(directory).Any())
                    break;

                Directory.Delete(directory);
            }
            catch (IOException)
            {
                break;
            }
            catch (UnauthorizedAccessException)
            {
                break;
            }

            directory = Path.GetDirectoryName(directory);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    public async Task CopyAsync(string sourceKey, string destinationKey, CancellationToken cancellationToken = default)
    {
        await using var source = await GetAsync(sourceKey, cancellationToken) ?? throw new FileNotFoundException($"Object '{sourceKey}' does not exist.");

        await PutAsync(destinationKey, source, null, cancellationToken);
    }

    /// <inheritdoc/>
    public Task<Uri> PresignGetAsync(string key, TimeSpan expiry, string downloadName, CancellationToken cancellationToken = default) => Task.FromResult<Uri>(null);

    /// <inheritdoc/>
    public Task<PresignedUpload> PresignPutAsync(string key, TimeSpan expiry, string contentType, CancellationToken cancellationToken = default) => Task.FromResult<PresignedUpload>(null);

    /// <inheritdoc/>
    public async Task CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(_root);

        var probe = Path.Combine(_root, $".health-{Guid.NewGuid():N}");

        try
        {
            await File.WriteAllBytesAsync(probe, [1], cancellationToken);
        }
        finally
        {
            TryDelete(probe);
        }
    }

    /// <summary>
    /// The path of a key. Refuses keys that would leave the root (.., absolute paths, drive letters).
    /// </summary>
    internal string PathOf(string key, bool allowRoot = false)
    {
        if (string.IsNullOrWhiteSpace(key) && !allowRoot)
            throw new ArgumentException("The key is required.", nameof(key));

        var relative = (key ?? string.Empty).Replace('\\', '/').TrimStart('/');

        if (relative.Split('/').Any(part => part is ".." or ".") || relative.Contains(':'))
            throw new ArgumentException($"The key '{key}' is not valid.", nameof(key));

        var path = Path.GetFullPath(Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar)));

        if (!path.StartsWith(_root, StringComparison.Ordinal) && !(allowRoot && path + Path.DirectorySeparatorChar == _root))
            throw new ArgumentException($"The key '{key}' is not valid.", nameof(key));

        return path;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Gone or in use; the next attempt or the retention pass deals with it.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
