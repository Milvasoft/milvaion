using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using StorageWorker.Services;

namespace StorageWorker.Jobs;

/// <summary>
/// Deletes one object, or the objects under a prefix with an explicit confirmation and a limit.
/// </summary>
public class StorageDeleteJob(IStorageClientFactory factory) : IAsyncJobWithResult<StorageDeleteJobData, StorageDeleteResult>
{
    /// <inheritdoc/>
    public Task<StorageDeleteResult> ExecuteAsync(IJobContext context) => StorageJobSupport.RunAsync(context, async () =>
    {
        var data = context.GetData<StorageDeleteJobData>() ?? throw new PermanentJobException("StorageDeleteJobData is required but was null");

        var singleKey = !string.IsNullOrWhiteSpace(data.Key);

        if (singleKey && !string.IsNullOrWhiteSpace(data.Prefix))
            throw new PermanentJobException("Set Key (one object) or Prefix (many objects), not both.");

        var connection = factory.Resolve(data.Connection, data.Bucket, data.Credentials);

        if (!data.DryRun)
            connection.EnsureWritable("Delete");

        var result = new StorageDeleteResult { Connection = connection.Name, Bucket = connection.Bucket, DryRun = data.DryRun };

        using var client = factory.Create(connection);

        if (singleKey)
        {
            var key = StorageKeys.NormalizeKey(data.Key);

            bool existed;

            if (data.DryRun)
                existed = await client.GetInfoAsync(connection.Bucket, key, context.CancellationToken) != null;
            else
                existed = await client.DeleteAsync(connection.Bucket, key, context.CancellationToken);

            if (!existed)
            {
                if (data.FailIfMissing)
                    throw new PermanentJobException($"Object '{key}' does not exist in '{connection.Bucket}'.");

                context.LogWarning($"Object '{key}' did not exist");
            }
            else
                result.Keys.Add(key);

            result.Count = result.Keys.Count;
            context.LogInformation($"{(data.DryRun ? "Would delete" : "Deleted")} {result.Count} object(s) in '{connection.Bucket}'");

            return result;
        }

        var prefix = StorageKeys.NormalizePrefix(data.Prefix);

        StorageLimits.EnsurePrefixDeleteAllowed(data, prefix);

        var limit = StorageLimits.Effective(data.MaxObjects, factory.Options.MaxObjectsPerJob);
        var (items, truncated) = await StorageJobSupport.CollectAsync(client, connection.Bucket, prefix, StorageGlob.Compile(data.Glob), data.Recursive, false, limit, context.CancellationToken);

        StorageLimits.EnsureWithinLimit(truncated ? limit + 1 : items.Count, limit, "Delete");

        result.Keys = [.. items.Select(i => i.Key)];
        result.Count = result.Keys.Count;

        if (!data.DryRun && result.Keys.Count > 0)
            await client.DeleteManyAsync(connection.Bucket, result.Keys, context.CancellationToken);

        context.LogInformation($"{(data.DryRun ? "Would delete" : "Deleted")} {result.Count} object(s) under '{connection.Bucket}/{prefix}'");

        return result;
    });
}
