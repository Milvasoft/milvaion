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
        var data = context.GetData<StorageCopyJobData>() ?? throw new PermanentJobException("StorageCopyJobData is required but was null");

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
        var data = context.GetData<StorageMoveJobData>() ?? throw new PermanentJobException("StorageMoveJobData is required but was null");

        return StorageTransfer.RunAsync(context, factory, data, move: true);
    });
}
