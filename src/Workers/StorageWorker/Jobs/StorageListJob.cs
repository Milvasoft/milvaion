using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using StorageWorker.Services;

namespace StorageWorker.Jobs;

/// <summary>
/// Lists objects of a bucket under a prefix, optionally filtered by a glob.
/// </summary>
public class StorageListJob(IStorageClientFactory factory) : IAsyncJobWithResult<StorageListJobData, StorageListResult>
{
    /// <inheritdoc/>
    public Task<StorageListResult> ExecuteAsync(IJobContext context) => StorageJobSupport.RunAsync(context, async () =>
    {
        var data = context.GetData<StorageListJobData>() ?? throw new PermanentJobException("StorageListJobData is required but was null");

        var connection = factory.Resolve(data.Connection, data.Bucket, data.Credentials);
        var prefix = StorageKeys.NormalizePrefix(data.Prefix);
        var glob = StorageGlob.Compile(data.Glob);
        var limit = StorageLimits.Effective(data.MaxResults, factory.Options.MaxListResults);

        context.LogInformation($"Listing '{connection.Bucket}/{prefix}' on '{connection.Name}' ({connection.Config.Provider}){(glob != null ? $" matching '{glob.Pattern}'" : "")}, recursive: {data.Recursive}, max: {limit}");

        using var client = factory.Create(connection);

        var (items, truncated) = await StorageJobSupport.CollectAsync(client, connection.Bucket, prefix, glob, data.Recursive, data.IncludePrefixes && !data.Recursive, limit, context.CancellationToken);

        context.LogInformation($"Found {items.Count} entr{(items.Count == 1 ? "y" : "ies")}{(truncated ? " (truncated)" : "")}");

        return new StorageListResult
        {
            Connection = connection.Name,
            Bucket = connection.Bucket,
            Prefix = prefix,
            Count = items.Count,
            TotalSize = items.Where(i => !i.IsPrefix).Sum(i => i.Size),
            Truncated = truncated,
            Objects = items
        };
    });
}
