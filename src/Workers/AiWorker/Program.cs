using AiWorker.Jobs;
using AiWorker.Options;
using AiWorker.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Utils;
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

// Configure AI Worker options
builder.Services.Configure<AiWorkerOptions>(builder.Configuration.GetSection(AiWorkerOptions.SectionKey));

// Register dynamic enum values for provider config names (must be before AddMilvaionWorkerWithJobs)
var aiWorkerConfig = builder.Configuration.GetSection(AiWorkerOptions.SectionKey).Get<AiWorkerOptions>();

if (aiWorkerConfig?.Providers?.Count > 0)
{
    JobDataTypeHelper.RegisterDynamicEnumValues(AiJobData.ProvidersKey, aiWorkerConfig.Providers.Keys);

    Console.WriteLine($"Registered {aiWorkerConfig.Providers.Count} AI provider configuration(s): {string.Join(", ", aiWorkerConfig.Providers.Keys)}");

    var models = aiWorkerConfig.GetModelChoices();

    if (models.Count > 0)
        JobDataTypeHelper.RegisterDynamicEnumValues(AiJobData.ModelsKey, models);

    Console.WriteLine($"Model choices: {(models.Count > 0 ? string.Join(", ", models) : "none")}");
}
else
{
    Console.WriteLine("WARNING: No AI provider configurations found in AiConfig:Providers");
}

// Register AI providers
builder.Services.AddHttpClient(GeminiAiProvider.HttpClientName, client => client.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddSingleton<IAiProvider, AnthropicAiProvider>();
builder.Services.AddSingleton<IAiProvider, OpenAiProvider>();
builder.Services.AddSingleton<IAiProvider, GeminiAiProvider>();

// Register Worker SDK with auto job discovery and consumer registration
builder.Services.AddMilvaionWorkerWithJobs(builder.Configuration);

// Add health checks
builder.Services.AddFileHealthCheck(builder.Configuration);

// Build and run
var host = builder.Build();

return await host.RunMilvaionWorkerAsync();
