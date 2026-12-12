using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using StorageWorker.Services;

namespace StorageWorker.Jobs;

/// <summary>
/// Copies one object or every object under a prefix, within a connection (server-side) or across connections and providers.
/// </summary>
public class StorageCopyJob(IStorageClientFactory factory) : IAsyncJobWithResult<StorageCopyJobData, StorageTransferResult>
{
    /// <inheritdoc/>
    public Task<StorageTransferResult> ExecuteAsync(IJobContext context) => StorageJobSupport.RunAsync(context, () =>
    {
        var data = context.GetRequiredData<StorageCopyJobData>();

        return StorageTransfer.RunAsync(context, factory, data, move: false);
    });
}

/// <summary>
/// Moves one object or every object under a prefix: copies them, then deletes the sources once every copy succeeded.
/// </summary>
public class StorageMoveJob(IStorageClientFactory factory) : IAsyncJobWithResult<StorageMoveJobData, StorageTransferResult>
{
    /// <inheritdoc/>
    public Task<StorageTransferResult> ExecuteAsync(IJobContext context) => StorageJobSupport.RunAsync(context, () =>
    {
        var data = context.GetRequiredData<StorageMoveJobData>();

        return StorageTransfer.RunAsync(context, factory, data, move: true);
    });
}
