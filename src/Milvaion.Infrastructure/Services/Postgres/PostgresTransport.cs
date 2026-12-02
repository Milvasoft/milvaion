using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Dtos.AdminDtos;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Messaging;
using Milvaion.Application.Utils.Enums;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// Prepares the PostgreSQL transport. Nothing to do before the application starts: the tables come from a migration, which a
/// hosted service applies, so <see cref="PostgresTransportMaintenanceService"/> declares the queues afterwards.
/// </summary>
public sealed class PostgresTransportInitializer : IMessageTransportInitializer
{
    /// <inheritdoc/>
    public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
}

/// <summary>
/// Declares the shared queues the API consumes, and dead-letters messages that were delivered too often without an answer.
/// A worker's job queue is declared when the worker connects.
/// </summary>
public class PostgresTransportMaintenanceService(PostgresMessageQueue queue, ILogger<PostgresTransportMaintenanceService> logger) : BackgroundService
{
    private static readonly TimeSpan _declareRetryDelay = TimeSpan.FromSeconds(2);

    /// <summary>
    /// Declares the shared queues.
    /// </summary>
    public Task DeclareQueuesAsync(CancellationToken cancellationToken) => queue.DeclareAsync(
    [
        WorkerConstant.Queues.WorkerLogs,
        WorkerConstant.Queues.WorkerHeartbeat,
        WorkerConstant.Queues.WorkerRegistration,
        WorkerConstant.Queues.StatusUpdates,
        WorkerConstant.Queues.FailedOccurrences,
        WorkerConstant.Queues.ExternalJobRegistration,
        WorkerConstant.Queues.ExternalJobOccurrence
    ], cancellationToken);

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(queue.Lease / 2);

        try
        {
            await DeclareUntilDoneAsync(stoppingToken);

            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    var deadLettered = await queue.SweepAsync(stoppingToken);

                    if (deadLettered > 0)
                        logger.LogWarning("Dead-lettered {Count} message(s) that were delivered too often without an answer", deadLettered);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not sweep the PostgreSQL queues");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    private async Task DeclareUntilDoneAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                await DeclareQueuesAsync(cancellationToken);

                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not declare the PostgreSQL queues. Trying again.");

                await Task.Delay(_declareRetryDelay, cancellationToken);
            }
        }
    }
}

/// <summary>
/// Queue statistics of the PostgreSQL transport.
/// </summary>
public sealed class PostgresQueueDepthMonitor(PostgresMessageQueue queue, IOptions<PostgresTransportOptions> options, ILoggerFactory loggerFactory) : IQueueDepthMonitor
{
    private const string _transport = "Postgres";

    private readonly PostgresTransportOptions _options = options.Value;
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<PostgresQueueDepthMonitor>();

    /// <inheritdoc/>
    public async Task<QueueDepthInfo> GetQueueDepthAsync(string queueName, CancellationToken cancellationToken = default)
    {
        var stats = await GetDetailedStatsAsync(queueName, cancellationToken);

        return new QueueDepthInfo
        {
            QueueName = stats.QueueName,
            MessageCount = stats.MessageCount,
            ConsumerCount = stats.ConsumerCount,
            HealthStatus = stats.HealthStatus,
            HealthMessage = stats.Note ?? $"{stats.MessagesReady} message(s) waiting",
            Transport = _transport
        };
    }

    /// <inheritdoc/>
    public async Task<bool> IsQueueHealthyAsync(string queueName, CancellationToken cancellationToken = default)
        => (await GetDetailedStatsAsync(queueName, cancellationToken)).HealthStatus is not QueueHealthStatus.Critical and not QueueHealthStatus.Unavailable;

    /// <inheritdoc/>
    public async Task<QueueStats> GetDetailedStatsAsync(string queueName, CancellationToken cancellationToken = default)
    {
        try
        {
            var depths = await queue.GetDepthsAsync(queueName, cancellationToken);

            return depths.Count > 0 ? ToStats(depths[0]) : Unavailable(queueName, "Queue does not exist.");
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "Failed to read the depth of queue {Queue}", queueName);

            return Unavailable(queueName, $"Depth not available: {ex.Message}");
        }
    }

    /// <inheritdoc/>
    public async Task<List<QueueStats>> GetAllQueueStatsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            return [.. (await queue.GetDepthsAsync(null, cancellationToken)).Select(ToStats)];
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "Failed to read the queue depths");

            return [];
        }
    }

    private QueueStats ToStats(PostgresQueueDepth depth) => new()
    {
        QueueName = depth.Queue,
        MessageCount = (uint)Math.Min(depth.Ready + depth.Leased, uint.MaxValue),
        MessagesReady = (uint)Math.Min(depth.Ready, uint.MaxValue),
        MessagesUnacknowledged = (uint)Math.Min(depth.Leased, uint.MaxValue),
        ConsumerCount = (uint)depth.Consumers,
        HealthStatus = depth.Ready >= _options.QueueDepthCriticalThreshold ? QueueHealthStatus.Critical
                     : depth.Ready >= _options.QueueDepthWarningThreshold ? QueueHealthStatus.Warning
                     : QueueHealthStatus.Healthy,
        Transport = _transport,
        Timestamp = DateTime.UtcNow
    };

    private static QueueStats Unavailable(string queueName, string note) => new()
    {
        QueueName = queueName,
        HealthStatus = QueueHealthStatus.Unavailable,
        Transport = _transport,
        Note = note,
        Timestamp = DateTime.UtcNow
    };
}
