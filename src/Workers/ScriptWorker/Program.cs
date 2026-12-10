using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Serilog;
using Serilog.Debugging;
using ScriptWorker.Options;
using ScriptWorker.Runners;
using ScriptWorker.Services;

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

builder.Services.Configure<ScriptWorkerOptions>(builder.Configuration.GetSection(ScriptWorkerOptions.SectionKey));

builder.Services.AddSingleton<DockerClientFactory>();
builder.Services.AddSingleton<DockerScriptRunner>();
builder.Services.AddSingleton<ProcessScriptRunner>();

// Register Worker SDK with auto job discovery and consumer registration
builder.Services.AddMilvaionWorkerWithJobs(builder.Configuration);

// Add health checks
builder.Services.AddFileHealthCheck(builder.Configuration);

// Build and run
var host = builder.Build();

// A broken configuration stops the worker here rather than failing every job.
var scriptOptions = host.Services.GetRequiredService<IOptions<ScriptWorkerOptions>>().Value;
var errors = ScriptRunSettings.Validate(scriptOptions);

if (errors.Count > 0)
    throw new InvalidOperationException("ScriptWorker configuration is invalid:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(e => " - " + e)));

Console.WriteLine($"ScriptWorker: Docker runner at {(string.IsNullOrWhiteSpace(scriptOptions.Docker.Endpoint) ? "the default Docker endpoint" : scriptOptions.Docker.Endpoint)}, network {(scriptOptions.Docker.AllowNetwork ? "allowed" : "off")}, custom images {(scriptOptions.Docker.AllowCustomImages ? "allowed" : "off")}");

if (scriptOptions.AllowProcessRunner)
    Console.WriteLine("WARNING: Script:AllowProcessRunner is on. Anyone who can create a job can run any code on this worker's machine as its user.");

return await host.RunMilvaionWorkerAsync();
