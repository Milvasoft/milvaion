using System.Net;
using k8s.Autorest;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Operator.Reconciliation;
using Milvaion.Operator.Resources;

namespace Milvaion.Operator.Kubernetes;

/// <summary>
/// Takes queued resources one at a time and reconciles them. One at a time keeps two CLI runs from planning against
/// the same jobs at once. The live file is refreshed between resources and every 15 seconds while idle, so a loop
/// stuck in one reconcile stops refreshing it and the liveness probe restarts the pod.
/// </summary>
public sealed class ReconcileLoop(WorkQueue queue, Reconciler reconciler, IOptions<OperatorOptions> options, ILogger<ReconcileLoop> logger) : BackgroundService
{
    private static readonly TimeSpan _idleTick = TimeSpan.FromSeconds(15);

    private readonly OperatorOptions _options = options.Value;

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            Touch();

            MilvaionResource resource;

            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken))
            {
                wait.CancelAfter(_idleTick);

                try
                {
                    resource = await queue.DequeueAsync(wait.Token);
                }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
                {
                    continue;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }

            await ReconcileAsync(resource, stoppingToken);
        }
    }

    private async Task ReconcileAsync(MilvaionResource resource, CancellationToken stoppingToken)
    {
        try
        {
            await reconciler.ReconcileAsync(resource, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (HttpOperationException ex) when (ex.Response?.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.NotFound)
        {
            // Changed or deleted meanwhile; the watch brings the newer copy.
            logger.LogDebug("{Kind} {Key} changed while it was reconciled ({Status}).", resource.Kind.Kind, resource.Key, ex.Response.StatusCode);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Reconciling {Kind} {Key} failed; it is retried at the next resync.", resource.Kind.Kind, resource.Key);
        }
    }

    private void Touch()
    {
        if (string.IsNullOrEmpty(_options.LiveFile))
            return;

        try
        {
            File.WriteAllText(_options.LiveFile, DateTimeOffset.UtcNow.ToString("O"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
