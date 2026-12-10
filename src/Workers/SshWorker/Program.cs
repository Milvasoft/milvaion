using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Utils;
using Serilog;
using Serilog.Debugging;
using SshWorker.Jobs;
using SshWorker.Options;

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

builder.Services.Configure<SshWorkerOptions>(builder.Configuration.GetSection(SshWorkerOptions.SectionKey));

// Offer the configured connection names in the dashboard's job data form (must be before AddMilvaionWorkerWithJobs)
var configuredConnections = builder.Configuration.GetSection(SshWorkerOptions.SectionKey).Get<SshWorkerOptions>()?.Connections;

JobDataTypeHelper.RegisterDynamicEnumValues(SshCommandJobData.ConnectionsConfigKey, configuredConnections?.Keys ?? Enumerable.Empty<string>());

// Register Worker SDK with auto job discovery and consumer registration
builder.Services.AddMilvaionWorkerWithJobs(builder.Configuration);

// Add health checks
builder.Services.AddFileHealthCheck(builder.Configuration);

// Build and run
var host = builder.Build();

// Broken options stop the worker here rather than failing the jobs that use them.
var sshOptions = host.Services.GetRequiredService<IOptions<SshWorkerOptions>>().Value;
var optionErrors = sshOptions.Validate();

if (optionErrors.Count > 0)
    throw new InvalidOperationException("SshWorker configuration is not valid:" + Environment.NewLine + string.Join(Environment.NewLine, optionErrors));

Console.WriteLine($"SshWorker: {sshOptions.Connections.Count} connection(s) configured: {string.Join(", ", sshOptions.Connections.Keys)}");

if (sshOptions.AllowUnknownHostKeys)
    Console.WriteLine("WARNING: SshWorker:AllowUnknownHostKeys is on. Connections without a HostKeyFingerprint accept any server key.");

return await host.RunMilvaionWorkerAsync();
