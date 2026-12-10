using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Utils;
using NoSqlWorker.Jobs;
using NoSqlWorker.Options;
using NoSqlWorker.Services;
using Serilog;
using Serilog.Debugging;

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

// Bind NoSQL Worker options from configuration
builder.Services.Configure<NoSqlWorkerOptions>(builder.Configuration.GetSection(NoSqlWorkerOptions.SectionKey));

// Register dynamic enum values for connection names (must be before AddMilvaionWorkerWithJobs)
var noSqlConfig = builder.Configuration.GetSection(NoSqlWorkerOptions.SectionKey).Get<NoSqlWorkerOptions>() ?? new NoSqlWorkerOptions();

RegisterConnections(NoSqlConfigKeys.MongoDb, "MongoDB", noSqlConfig.MongoDb?.Keys);
RegisterConnections(NoSqlConfigKeys.Redis, "Redis", noSqlConfig.Redis?.Keys);
RegisterConnections(NoSqlConfigKeys.Search, "Elasticsearch/OpenSearch", noSqlConfig.Search?.Keys);

builder.Services.AddSingleton<MongoClientProvider>();
builder.Services.AddSingleton<RedisConnectionProvider>();
builder.Services.AddSingleton<SearchClientProvider>();

// Register Worker SDK with auto job discovery and consumer registration
builder.Services.AddMilvaionWorkerWithJobs(builder.Configuration);

// Add health checks
builder.Services.AddFileHealthCheck(builder.Configuration);

// Build and run
var host = builder.Build();

return await host.RunMilvaionWorkerAsync();

static void RegisterConnections(string configKey, string kind, ICollection<string> names)
{
    if (names?.Count > 0)
    {
        JobDataTypeHelper.RegisterDynamicEnumValues(configKey, names);
        Console.WriteLine($"Registered {names.Count} {kind} connection(s): {string.Join(", ", names)}");
    }
    else
        Console.WriteLine($"No {kind} connections configured in {configKey}");
}
