using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using StorageWorker.Jobs;

namespace StorageWorker.Services;

/// <summary>
/// Copies or moves objects within a connection (server-side) or across connections and providers (through a temporary file).
/// </summary>
public static class StorageTransfer
{
    /// <summary>
    /// Runs a copy, or a move when <paramref name="move"/> is true.
    /// </summary>
    public static async Task<StorageTransferResult> RunAsync(IJobContext context, IStorageClientFactory factory, StorageCopyJobData data, bool move)
    {
        var operation = move ? "Move" : "Copy";

        if (data?.Source == null || data.Destination == null)
            throw new PermanentJobException("Source and Destination are required.");

        var source = factory.Resolve(data.Source.Connection, data.Source.Bucket, data.Source.Credentials);

        var destinationName = string.IsNullOrWhiteSpace(data.Destination.Connection) ? data.Source.Connection : data.Destination.Connection;
        var destinationCredentials = StorageConnectionResolver.HasAny(data.Destination.Credentials) || !string.IsNullOrWhiteSpace(data.Destination.Connection)
            ? data.Destination.Credentials
            : data.Source.Credentials;
        var destination = factory.Resolve(destinationName, data.Destination.Bucket, destinationCredentials);

        destination.EnsureWritable(operation);

        if (move)
            source.EnsureWritable(operation);

        var singleKey = !string.IsNullOrWhiteSpace(data.Source.Key);

        if (singleKey == !string.IsNullOrWhiteSpace(data.Source.Prefix))
            throw new PermanentJobException("Set exactly one of Source.Key (one object) or Source.Prefix (many objects).");

        var serverSide = string.Equals(source.Name, destination.Name, StringComparison.Ordinal)
                         && StorageJobSupport.SameCredentials(data.Source.Credentials, destinationCredentials);

        using var sourceClient = factory.Create(source);
        using var destinationClient = serverSide ? null : factory.Create(destination);

        // Build the plan first: every check and the limit apply before anything is written
        var plan = new List<(StorageObjectInfo Object, string DestinationKey)>();

        if (singleKey)
        {
            var key = StorageKeys.NormalizeKey(data.Source.Key, "Source.Key");
            var info = await sourceClient.GetInfoAsync(source.Bucket, key, context.CancellationToken)
                       ?? throw new PermanentJobException($"Source object '{key}' does not exist in '{source.Bucket}'.");

            plan.Add((info, StorageKeys.DestinationKeyForSingle(key, data.Destination.Key)));
        }
        else
        {
            var prefix = StorageKeys.NormalizePrefix(data.Source.Prefix);
            var limit = StorageLimits.Effective(data.MaxObjects, factory.Options.MaxObjectsPerJob);
            var (items, truncated) = await StorageJobSupport.CollectAsync(sourceClient, source.Bucket, prefix, StorageGlob.Compile(data.Glob), data.Recursive, false, limit, context.CancellationToken);

            StorageLimits.EnsureWithinLimit(truncated ? limit + 1 : items.Count, limit, operation);

            var destinationPrefix = string.IsNullOrWhiteSpace(data.Destination.Prefix) ? data.Destination.Key : data.Destination.Prefix;

            plan.AddRange(items.Select(i => (i, StorageKeys.DestinationKeyForPrefix(i.Key, prefix, destinationPrefix))));
        }

        if (plan.Any(p => serverSide && source.Bucket == destination.Bucket && p.Object.Key == p.DestinationKey))
            throw new PermanentJobException($"{operation} source and destination are the same object.");

        context.LogInformation($"{operation}: {plan.Count} object(s) from '{source.Name}:{source.Bucket}' to '{destination.Name}:{destination.Bucket}'{(serverSide ? " (server-side)" : "")}");

        var result = new StorageTransferResult
        {
            Operation = operation,
            SourceConnection = source.Name,
            SourceBucket = source.Bucket,
            DestinationConnection = destination.Name,
            DestinationBucket = destination.Bucket,
            ServerSide = serverSide
        };

        var targetClient = destinationClient ?? sourceClient;

        foreach (var (obj, destinationKey) in plan)
        {
            context.CancellationToken.ThrowIfCancellationRequested();

            if (!data.Overwrite && await targetClient.GetInfoAsync(destination.Bucket, destinationKey, context.CancellationToken) != null)
                throw new StorageObjectExistsException(destination.Bucket, destinationKey);

            if (serverSide)
                await sourceClient.CopyAsync(source.Bucket, obj.Key, destination.Bucket, destinationKey, context.CancellationToken);
            else
                await CopyThroughFileAsync(context, factory, sourceClient, source.Bucket, obj, destinationClient, destination.Bucket, destinationKey, data.Overwrite);

            result.Items.Add(new StorageTransferItem { SourceKey = obj.Key, DestinationKey = destinationKey, Size = obj.Size });
            result.TotalSize += obj.Size;
        }

        result.Count = result.Items.Count;

        if (move && plan.Count > 0)
        {
            // Sources are deleted only once every copy succeeded
            await sourceClient.DeleteManyAsync(source.Bucket, [.. plan.Select(p => p.Object.Key)], context.CancellationToken);
            context.LogInformation($"Deleted {plan.Count} source object(s)");
        }

        context.LogInformation($"{operation} finished: {result.Count} object(s), {result.TotalSize} byte(s)");

        return result;
    }

    private static async Task CopyThroughFileAsync(IJobContext context,
                                                   IStorageClientFactory factory,
                                                   IStorageClient sourceClient,
                                                   string sourceBucket,
                                                   StorageObjectInfo obj,
                                                   IStorageClient destinationClient,
                                                   string destinationBucket,
                                                   string destinationKey,
                                                   bool overwrite)
    {
        var tempFile = StorageJobSupport.NewTempFile(factory.Options.WorkingDirectory);

        try
        {
            StorageObjectInfo downloaded;

            await using (var target = File.Create(tempFile))
                downloaded = await sourceClient.DownloadAsync(sourceBucket, obj.Key, target, context.CancellationToken);

            if (downloaded == null)
                throw new PermanentJobException($"Source object '{obj.Key}' disappeared during the copy.");

            await using var content = File.OpenRead(tempFile);

            var contentType = downloaded.ContentType ?? obj.ContentType ?? ContentTypes.Guess(destinationKey);

            await destinationClient.UploadAsync(destinationBucket, destinationKey, content, contentType, null, overwrite, context.CancellationToken);
        }
        finally
        {
            StorageJobSupport.TryDelete(tempFile);
        }
    }
}
