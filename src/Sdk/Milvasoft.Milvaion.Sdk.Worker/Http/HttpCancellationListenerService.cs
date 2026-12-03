using Microsoft.Extensions.Hosting;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.RabbitMQ;
using System.Diagnostics;

namespace Milvasoft.Milvaion.Sdk.Worker.Http;

/// <summary>
/// Asks the gateway for cancelled jobs with long polls and stops those that run here.
/// </summary>
public sealed class HttpCancellationListenerService(WorkerGatewayClient client, IMilvaLogger logger) : BackgroundService
{
    private const int _waitSeconds = 20;
    private const int _maxOccurrences = 1000;

    private static readonly TimeSpan _errorDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _minimumPollTime = TimeSpan.FromSeconds(1);

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await client.WaitUntilRegisteredAsync(stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var watch = Stopwatch.StartNew();
                    var running = CancellationListenerService.GetRunningJobs().Take(_maxOccurrences).ToList();
                    var stopped = 0;

                    foreach (var occurrenceId in await client.GetCancellationsAsync(running, _waitSeconds, stoppingToken))
                    {
                        if (CancellationListenerService.TryCancel(occurrenceId))
                            stopped++;
                    }

                    if (stopped == 0 && watch.Elapsed < _minimumPollTime)
                        await Task.Delay(_minimumPollTime, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger?.Warning(ex, "Could not ask for cancellations. Trying again in {Delay}s.", _errorDelay.TotalSeconds);

                    await Task.Delay(_errorDelay, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }
}
