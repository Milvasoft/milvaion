using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using StorageWorker.Jobs;

namespace StorageWorker.Services;

/// <summary>
/// Shared plumbing of the storage jobs.
/// </summary>
public static class StorageJobSupport
{
    /// <summary>
    /// Runs a job body and turns provider errors that a retry cannot fix into <see cref="PermanentJobException"/>.
    /// </summary>
    public static async Task<T> RunAsync<T>(IJobContext context, Func<Task<T>> body)
    {
        try
        {
            return await body();
        }
        catch (StorageObjectExistsException ex)
        {
            throw new PermanentJobException(ex.Message, ex);
        }
        catch (StorageProviderException ex) when (StorageLimits.IsPermanentStatus(ex.StatusCode))
        {
            context.LogError(ex.Message);
            throw new PermanentJobException(ex.Message, ex);
        }
        catch (StorageProviderException ex)
        {
            context.LogError(ex.Message);
            throw;
        }
        catch (FormatException ex)
        {
            // Malformed credentials (for example an invalid service account JSON or account key)
            throw new PermanentJobException($"Invalid connection settings: {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Lists matching objects, at most <paramref name="limit"/>. Truncated is true when at least one more matched.
    /// </summary>
    public static async Task<(List<StorageObjectInfo> Items, bool Truncated)> CollectAsync(IStorageClient client,
                                                                                           string bucket,
                                                                                           string prefix,
                                                                                           StorageGlob glob,
                                                                                           bool recursive,
                                                                                           bool includePrefixes,
                                                                                           int limit,
                                                                                           CancellationToken cancellationToken)
    {
        // A glob that spans folders needs the whole tree even when only the first level is wanted
        var listRecursively = recursive || glob?.SpansFolders == true;
        var items = new List<StorageObjectInfo>();

        await foreach (var item in client.ListAsync(bucket, prefix, listRecursively, cancellationToken))
        {
            if (item.IsPrefix && !includePrefixes)
                continue;

            // Folder placeholder objects ("folder/") some tools create
            if (!item.IsPrefix && item.Key.EndsWith('/') && item.Size == 0)
                continue;

            if (!StorageKeys.Matches(item.Key, prefix, item.IsPrefix ? null : glob, recursive))
                continue;

            if (items.Count >= limit)
                return (items, true);

            items.Add(item);
        }

        return (items, false);
    }

    /// <summary>
    /// A new path for a temporary file inside the working directory.
    /// </summary>
    public static string NewTempFile(string workingDirectory)
    {
        var folder = Path.Combine(Path.GetFullPath(workingDirectory), ".tmp");

        Directory.CreateDirectory(folder);

        return Path.Combine(folder, Guid.NewGuid().ToString("N"));
    }

    /// <summary>
    /// Deletes a file, ignoring errors.
    /// </summary>
    public static void TryDelete(string path)
    {
        try
        {
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>
    /// Whether two credential sets are the same (both empty counts as the same).
    /// </summary>
    public static bool SameCredentials(StorageCredentials a, StorageCredentials b)
    {
        if (!StorageConnectionResolver.HasAny(a) && !StorageConnectionResolver.HasAny(b))
            return true;

        if (a == null || b == null)
            return false;

        return a.AccessKey == b.AccessKey && a.SecretKey == b.SecretKey && a.SessionToken == b.SessionToken
               && a.ConnectionString == b.ConnectionString && a.AccountKey == b.AccountKey && a.SasToken == b.SasToken
               && a.ServiceAccountJson == b.ServiceAccountJson;
    }
}
