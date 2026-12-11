using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Audit;
using Milvaion.Infrastructure.Services.Audit;

namespace Milvaion.Infrastructure;

/// <summary>
/// Registration of the audit trail: writing rows, the tamper-evident chain and forwarding to SIEMs.
/// </summary>
public static class AuditServiceCollectionExtensions
{
    /// <summary>
    /// Adds the audit trail, the chain sealer and the forwarders.
    /// </summary>
    public static IServiceCollection AddAuditTrail(this IServiceCollection services)
    {
        services.AddScoped<IAuditTrail, AuditTrail>();
        services.AddScoped<IAuditChainService, AuditChainService>();
        services.AddScoped<IAuditForwardingService, AuditForwardingService>();
        services.AddHttpClient(AuditSenders.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan);
        services.AddHostedService<AuditPipelineService>();

        return services;
    }
}

/// <summary>
/// Every few seconds seals the new audit rows into the chain, then delivers them to the forwarders.
/// </summary>
/// <remarks>
/// Quiet by design: a failed pass is logged at debug level and the next one retries. Delivery failures are kept on the
/// forwarder, where the panel shows them.
/// </remarks>
public sealed class AuditPipelineService(IServiceScopeFactory scopeFactory, ILogger<AuditPipelineService> logger) : BackgroundService
{
    /// <summary>Time between passes.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Lets the API start (and migrations run) first.
        await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        using var timer = new PeriodicTimer(Interval);
        string lastProblem = null;

        do
        {
            try
            {
                await using (var scope = scopeFactory.CreateAsyncScope())
                    await scope.ServiceProvider.GetRequiredService<IAuditChainService>().SealAsync(stoppingToken);

                await using (var scope = scopeFactory.CreateAsyncScope())
                    await scope.ServiceProvider.GetRequiredService<IAuditForwardingService>().ForwardAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // A pass that fails the same way every few seconds is logged once, until it changes or recovers.
                var problem = $"{ex.GetType().Name}: {ex.Message}";

                if (problem != lastProblem)
                    logger.LogWarning(ex, "Audit pipeline pass failed.");

                lastProblem = problem;
                continue;
            }

            lastProblem = null;
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
