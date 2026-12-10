using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using StorageWorker.Services;

namespace StorageWorker.Jobs;

/// <summary>
/// Generates a presigned URL that lets its holder download or upload one object without credentials until it expires.
/// </summary>
public class StoragePresignJob(IStorageClientFactory factory) : IAsyncJobWithResult<StoragePresignJobData, StoragePresignResult>
{
    /// <inheritdoc/>
    public Task<StoragePresignResult> ExecuteAsync(IJobContext context) => StorageJobSupport.RunAsync(context, async () =>
    {
        var data = context.GetData<StoragePresignJobData>() ?? throw new PermanentJobException("StoragePresignJobData is required but was null");

        var connection = factory.Resolve(data.Connection, data.Bucket, data.Credentials);
        var key = StorageKeys.NormalizeKey(data.Key);
        var expiry = StorageLimits.PresignExpiry(data.ExpirySeconds, factory.Options.MaxPresignExpirySeconds);

        if (data.Method == PresignMethod.Put)
            connection.EnsureWritable("A presigned upload URL");

        using var client = factory.Create(connection);

        var expiresAt = DateTimeOffset.UtcNow.Add(expiry);
        var url = await client.GetPresignedUrlAsync(connection.Bucket, key, data.Method, expiry, data.ContentType, context.CancellationToken);

        // The URL itself is not logged: it is a bearer credential
        context.LogInformation($"Presigned {data.Method} URL for '{connection.Bucket}/{key}' on '{connection.Name}', valid until {expiresAt:O}");

        return new StoragePresignResult
        {
            Url = url,
            Method = data.Method.ToString().ToUpperInvariant(),
            ExpiresAt = expiresAt,
            Bucket = connection.Bucket,
            Key = key
        };
    });
}
