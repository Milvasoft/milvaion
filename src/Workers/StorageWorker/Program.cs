using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Utils;
using Serilog;
using Serilog.Debugging;
using StorageWorker.Jobs;
using StorageWorker.Options;
using StorageWorker.Services;

// Build host
var builder = Host.CreateApplicationBuilder(args);

// Configure logging
SelfLog.Enable(Console.Error);

builder.Services.AddSerilog((sp, loggerConfig) =>
{
    var workerOptions = sp.GetService(typeof(IOptions<WorkerOptions>)) as IOptions<WorkerOptions>;

    loggerConfig.ReadFrom.Configuration(builder.Configuration)
                .WriteTo.Console()
                .Enrich.WithProperty("Environment", Environment.GetEnvironmentVariable("MILVA_ENV") ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"))
                .Enrich.WithProperty("AppName", workerOptions?.Value?.WorkerId)
                .Enrich.WithProperty("InstanceId", workerOptions?.Value?.InstanceId);

    var seqEnabled = builder.Configuration.GetSection("Logging:Seq:Enabled").Get<bool>();

    if (seqEnabled)
    {
        var seqUri = builder.Configuration.GetSection("Logging:Seq:Uri").Get<string>();

        if (!string.IsNullOrWhiteSpace(seqUri))
            loggerConfig.WriteTo.Seq(seqUri);
    }
});

// Bind Storage Worker options from configuration
builder.Services.Configure<StorageWorkerOptions>(builder.Configuration.GetSection(StorageWorkerOptions.SectionKey));

// Register dynamic enum values for connection names (must be before AddMilvaionWorkerWithJobs)
var storageConfig = builder.Configuration.GetSection(StorageWorkerOptions.SectionKey).Get<StorageWorkerOptions>();

if (storageConfig?.Connections?.Count > 0)
{
    JobDataTypeHelper.RegisterDynamicEnumValues(StorageConfigKeys.Connections, storageConfig.Connections.Keys);

    Console.WriteLine($"Registered {storageConfig.Connections.Count} storage connection(s): {string.Join(", ", storageConfig.Connections.Keys)}");
}
else
{
    Console.WriteLine($"WARNING: No storage connections configured in {StorageConfigKeys.Connections}");
}

builder.Services.AddSingleton<IStorageClientFactory, StorageClientFactory>();
builder.Services.AddSingleton<UrlSourcePolicy>();

// HttpClient for uploads from a URL. Every connection it opens is checked by UrlSourcePolicy (redirects and DNS rebinding included).
builder.Services.AddHttpClient(StorageUploadJob.UrlSourceClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
                .ConfigurePrimaryHttpMessageHandler(sp =>
                {
                    var handler = new SocketsHttpHandler
                    {
                        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                        AutomaticDecompression = System.Net.DecompressionMethods.All,
                        MaxAutomaticRedirections = 5
                    };

                    sp.GetRequiredService<UrlSourcePolicy>().Apply(handler);

                    return handler;
                });

// Register Worker SDK with auto job discovery and consumer registration
builder.Services.AddMilvaionWorkerWithJobs(builder.Configuration);

// Add health checks
builder.Services.AddFileHealthCheck(builder.Configuration);

// Build and run
var host = builder.Build();

var workingDirectory = Path.GetFullPath(storageConfig?.WorkingDirectory ?? new StorageWorkerOptions().WorkingDirectory);

Directory.CreateDirectory(workingDirectory);
Console.WriteLine($"Storage working directory: {workingDirectory}");

return await host.RunMilvaionWorkerAsync();
