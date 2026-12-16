using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Execution;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;

namespace Milvaion.Infrastructure.Services.Execution;

/// <summary>
/// Settings of durable execution.
/// </summary>
public class DurableExecutionOptions
{
    /// <summary>
    /// Configuration section.
    /// </summary>
    public const string SectionKey = "MilvaionConfig:DurableExecution";

    /// <summary>
    /// How often suspended occurrences are looked at, in milliseconds.
    /// </summary>
    public int ResumeIntervalMs { get; set; } = 1000;

    /// <summary>
    /// Occurrences resumed in one pass.
    /// </summary>
    public int BatchSize { get; set; } = 200;
}

/// <summary>
/// Sends suspended occurrences again when their timer is due, their event arrived or their wait timed out. Several API
/// instances may run it: each pass claims its occurrences with <c>FOR UPDATE SKIP LOCKED</c>.
/// </summary>
public sealed class DurableResumeService(IDurableExecution durable, IOptions<DurableExecutionOptions> options, ILoggerFactory loggerFactory) : BackgroundService
{
    private static readonly TimeSpan _cleanupInterval = TimeSpan.FromMinutes(5);

    private readonly IDurableExecution _durable = durable;
    private readonly DurableExecutionOptions _options = options.Value;
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<DurableResumeService>();

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var interval = TimeSpan.FromMilliseconds(Math.Max(100, _options.ResumeIntervalMs));
        var batchSize = Math.Clamp(_options.BatchSize, 1, 5000);
        var nextCleanup = DateTime.UtcNow + _cleanupInterval;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                // A full batch means more are due: go on without waiting.
                var resumed = await _durable.ResumeDueAsync(batchSize, stoppingToken);

                if (resumed > 0)
                    _logger.Debug("Resumed {Count} suspended occurrences", resumed);

                if (DateTime.UtcNow >= nextCleanup)
                {
                    nextCleanup = DateTime.UtcNow + _cleanupInterval;
                    await _durable.CleanupEventsAsync(stoppingToken);
                }

                if (resumed >= batchSize)
                    continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.Warning(ex, "Resuming suspended occurrences failed; trying again");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }
}
