using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Files;

namespace Milvaion.Infrastructure.BackgroundServices;

/// <summary>
/// Removes stored files past their expiry, and uploads that were started but never confirmed, together with their
/// objects in the file store. Runs every <see cref="FileStoreOptions.CleanupIntervalMinutes"/>; 0 disables it.
/// </summary>
/// <remarks>
/// Like the other housekeeping services it is silent and resilient: a failed pass is logged at debug level and the next
/// one retries. Several API instances may run it at once: deleting an object or a row twice is harmless.
/// </remarks>
public class FileRetentionService(IServiceScopeFactory scopeFactory,
                                  IOptionsMonitor<FileStoreOptions> options,
                                  ILogger<FileRetentionService> logger) : BackgroundService
{
    private const int _batchSize = 500;

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(3), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            var interval = options.CurrentValue.CleanupIntervalMinutes;

            if (interval > 0 && options.CurrentValue.Enabled)
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    logger.LogDebug(ex, "Stored file retention pass failed.");
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromMinutes(Math.Max(1, interval > 0 ? interval : 60)), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// One pass: removes batches until none is left. Returns how many files were removed.
    /// </summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var total = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            using var scope = scopeFactory.CreateScope();
            var files = scope.ServiceProvider.GetRequiredService<IFileService>();

            var removed = await files.RemoveExpiredAsync(DateTime.UtcNow, _batchSize, cancellationToken);

            total += removed;

            if (removed < _batchSize)
                break;
        }

        if (total > 0)
            logger.LogInformation("Removed {Count} expired stored file(s).", total);

        return total;
    }
}
