using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Milvaion.Infrastructure.Services.Postgres;

/// <summary>
/// Deletes expired coordination rows. Nothing depends on it for correctness: readers already ignore expired rows.
/// </summary>
public class PostgresCoordinationCleanupService(NpgsqlDataSource dataSource, ILogger<PostgresCoordinationCleanupService> logger) : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromMinutes(1);

    // Separate statements: one transaction over all tables could deadlock with another instance's cleanup.
    private static readonly string[] _statements =
    [
        """DELETE FROM "CoordinationEntries" WHERE "ExpiresAt" <= clock_timestamp()""",
        """DELETE FROM "CoordinationTimeline" WHERE "At" < clock_timestamp() - interval '5 minutes'""",
        """DELETE FROM "CoordinationJobCounts" WHERE "ExpiresAt" <= clock_timestamp()""",
        """DELETE FROM "CoordinationWorkerInstances" WHERE "ExpiresAt" <= clock_timestamp()""",
        """DELETE FROM "CoordinationWorkers" WHERE "ExpiresAt" <= clock_timestamp()"""
    ];

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_interval);

        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                try
                {
                    await CleanAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Could not delete expired coordination rows");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    /// <summary>
    /// Runs one cleanup pass.
    /// </summary>
    public async Task CleanAsync(CancellationToken cancellationToken)
    {
        foreach (var statement in _statements)
            await dataSource.ExecuteAsync(statement, cancellationToken);
    }
}
