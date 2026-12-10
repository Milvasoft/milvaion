using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using StorageWorker.Services;
using System.Text;

namespace StorageWorker.Jobs;

/// <summary>
/// Downloads an object into the working directory and/or returns it inline when it is small.
/// </summary>
public class StorageDownloadJob(IStorageClientFactory factory) : IAsyncJobWithResult<StorageDownloadJobData, StorageDownloadResult>
{
    /// <inheritdoc/>
    public Task<StorageDownloadResult> ExecuteAsync(IJobContext context) => StorageJobSupport.RunAsync(context, async () =>
    {
        var data = context.GetData<StorageDownloadJobData>() ?? throw new PermanentJobException("StorageDownloadJobData is required but was null");

        if (!data.SaveToFile && !data.ReturnContent)
            throw new PermanentJobException("Set SaveToFile, ReturnContent or both.");

        var connection = factory.Resolve(data.Connection, data.Bucket, data.Credentials);
        var key = StorageKeys.NormalizeKey(data.Key);
        var options = factory.Options;

        // Resolved before the download so an invalid path fails without transferring anything
        var targetFile = data.SaveToFile ? StorageKeys.ResolveLocalPath(options.WorkingDirectory, string.IsNullOrWhiteSpace(data.LocalPath) ? key : data.LocalPath) : null;
        var downloadFile = StorageJobSupport.NewTempFile(options.WorkingDirectory);

        context.LogInformation($"Downloading '{connection.Bucket}/{key}' from '{connection.Name}' ({connection.Config.Provider})");

        try
        {
            using var client = factory.Create(connection);

            StorageObjectInfo info;

            await using (var target = File.Create(downloadFile))
                info = await client.DownloadAsync(connection.Bucket, key, target, context.CancellationToken);

            var result = new StorageDownloadResult { Connection = connection.Name, Bucket = connection.Bucket, Key = key };

            if (info == null)
            {
                if (!data.IgnoreMissing)
                    throw new PermanentJobException($"Object '{key}' does not exist in '{connection.Bucket}'.");

                context.LogWarning($"Object '{key}' does not exist; IgnoreMissing is set");

                return result;
            }

            var size = new FileInfo(downloadFile).Length;

            result.Found = true;
            result.Size = size;
            result.ETag = info.ETag;
            result.ContentType = info.ContentType;

            if (data.ReturnContent)
            {
                if (options.MaxInlineContentBytes > 0 && size > options.MaxInlineContentBytes)
                {
                    result.ContentOmitted = true;
                    context.LogWarning($"Object is {size} bytes, over the inline limit of {options.MaxInlineContentBytes}; content not returned");
                }
                else
                {
                    var bytes = await File.ReadAllBytesAsync(downloadFile, context.CancellationToken);

                    result.ContentEncoding = data.ContentEncoding.ToString();
                    result.Content = data.ContentEncoding == InlineContentEncoding.Base64 ? Convert.ToBase64String(bytes) : Encoding.UTF8.GetString(bytes);
                }
            }

            if (targetFile != null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
                File.Move(downloadFile, targetFile, overwrite: true);
                result.LocalPath = StorageKeys.ToRelativePath(options.WorkingDirectory, targetFile);
            }

            context.LogInformation($"Downloaded {size} byte(s){(result.LocalPath != null ? $" to '{result.LocalPath}'" : "")}");

            return result;
        }
        finally
        {
            StorageJobSupport.TryDelete(downloadFile);
        }
    });
}
