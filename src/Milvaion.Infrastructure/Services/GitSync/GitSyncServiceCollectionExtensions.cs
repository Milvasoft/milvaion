using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Milvaion.Application.GitSync;
using Milvaion.Infrastructure.Services.GitSync;

namespace Milvaion.Infrastructure;

/// <summary>
/// Registration of Git sync.
/// </summary>
public static class GitSyncServiceCollectionExtensions
{
    /// <summary>
    /// Adds Git sync: the git client, the service and the scheduled checks.
    /// </summary>
    public static IServiceCollection AddGitSync(this IServiceCollection services)
    {
        services.AddSingleton<IGitClient>(_ => new GitCliClient());
        services.AddScoped<IGitSyncService, GitSyncService>();
        services.AddHostedService<GitSyncSchedulerService>();

        return services;
    }
}

/// <summary>
/// Runs the scheduled Git checks of the projects that asked for them, once a minute.
/// </summary>
public sealed class GitSyncSchedulerService(IServiceScopeFactory scopeFactory, ILogger<GitSyncSchedulerService> logger) : BackgroundService
{
    /// <summary>Time between passes.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Lets the API start (and migrations run) first.
        await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        using var timer = new PeriodicTimer(Interval);

        do
        {
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();

                await scope.ServiceProvider.GetRequiredService<IGitSyncService>().RunScheduledAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Scheduled Git sync pass failed.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
