using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvasoft.Fulow.Sdk.Worker.Options;
using Milvasoft.Fulow.Sdk.Worker.Quartz.Listeners;
using Milvasoft.Fulow.Sdk.Worker.Quartz.Services;
using Milvasoft.Fulow.Sdk.Worker.Utils;
using Quartz;

namespace Milvasoft.Fulow.Sdk.Worker.Quartz.Extensions;

/// <summary>
/// Extension methods for configuring Fulow Quartz integration.
/// </summary>
public static class QuartzFulowExtensions
{
    /// <summary>
    /// Adds Fulow integration services for Quartz.
    /// This registers the publisher and listeners needed to report Quartz jobs to Fulow.
    /// Also registers core worker services (heartbeat, status updates, etc.) without JobConsumer.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configuration">The configuration.</param>
    /// <returns>The service collection for chaining.</returns>
    public static IServiceCollection AddFulowQuartzIntegration(this IServiceCollection services, IConfiguration configuration)
    {
        // 1. Register core worker services WITHOUT JobConsumer/JobExecutor
        services.AddFulowWorkerCore(configuration, requireJobConsumers: false);

        // 2. Bind Quartz-specific options
        var options = new FulowExternalSchedulerOptions();

        configuration.GetSection(FulowExternalSchedulerOptions.SectionKey).Bind(options);

        services.AddSingleton(options);

        // 3. Register ExternalJobPublisher for publishing job events (RabbitMQ, or the worker gateway for Http/Grpc)
        services.AddSingleton<IExternalJobPublisher>(sp =>
        {
            var loggerFactory = sp.GetService<ILoggerFactory>();
            return new ExternalJobPublisher(sp.GetService<IOptions<WorkerOptions>>(), loggerFactory);
        });

        // 4. Register listeners (will be added to Quartz via UseFulow)
        services.AddSingleton<FulowJobListener>();
        services.AddSingleton<FulowSchedulerListener>();

        // 5. Register ExternalJobRegistry for collecting job configs
        services.AddSingleton<ExternalJobRegistry>();

        Console.WriteLine("[Quartz] Fulow Quartz integration registered. Jobs will be discovered at startup.");

        return services;
    }

    /// <summary>
    /// Configures Quartz to use Fulow integration listeners.
    /// Call this inside AddQuartz() configuration.
    /// </summary>
    /// <param name="quartz">The Quartz service collection configurator.</param>
    /// <param name="services">The service collection (for future extensibility).</param>
    /// <returns>The Quartz configurator for chaining.</returns>
    public static IServiceCollectionQuartzConfigurator UseFulow(this IServiceCollectionQuartzConfigurator quartz)
    {
        quartz.AddJobListener<FulowJobListener>();
        quartz.AddSchedulerListener<FulowSchedulerListener>();

        return quartz;
    }

    /// <summary>
    /// Generates a consistent external job ID from the Quartz JobKey.
    /// </summary>
    public static string GetExternalJobId(this JobKey jobKey) => jobKey.ToString();
}
