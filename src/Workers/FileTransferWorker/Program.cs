using FileTransferWorker.Jobs;
using FileTransferWorker.Options;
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

builder.Services.Configure<FileTransferWorkerOptions>(builder.Configuration.GetSection(FileTransferWorkerOptions.SectionKey));

// Offer the configured connection and key names in the dashboard's job data forms (must be before AddMilvaionWorkerWithJobs)
var configured = builder.Configuration.GetSection(FileTransferWorkerOptions.SectionKey).Get<FileTransferWorkerOptions>();

JobDataTypeHelper.RegisterDynamicEnumValues(EndpointSettings.ConnectionsConfigKey, configured?.Connections?.Keys ?? Enumerable.Empty<string>());
JobDataTypeHelper.RegisterDynamicEnumValues(PgpJobDataBase.KeysConfigKey, configured?.PgpKeys?.Keys ?? Enumerable.Empty<string>());

// Register Worker SDK with auto job discovery and consumer registration
builder.Services.AddMilvaionWorkerWithJobs(builder.Configuration);

// Add health checks
builder.Services.AddFileHealthCheck(builder.Configuration);

// Build and run
var host = builder.Build();

// Broken options stop the worker here rather than failing the jobs that use them.
var fileOptions = host.Services.GetRequiredService<IOptions<FileTransferWorkerOptions>>().Value;
var optionErrors = fileOptions.Validate();

if (optionErrors.Count > 0)
    throw new InvalidOperationException("FileTransferWorker configuration is not valid:" + Environment.NewLine + string.Join(Environment.NewLine, optionErrors));

Directory.CreateDirectory(fileOptions.WorkingDirectory);

Console.WriteLine($"FileTransferWorker: workspaces in {Path.GetFullPath(fileOptions.WorkingDirectory)}, {fileOptions.Connections.Count} connection(s): {string.Join(", ", fileOptions.Connections.Keys)}, {fileOptions.PgpKeys.Count} PGP key(s)");

if (fileOptions.AllowUnknownHostKeys)
    Console.WriteLine("WARNING: FileTransferWorker:AllowUnknownHostKeys is on. SFTP endpoints without a HostKeyFingerprint accept any server key.");

if (fileOptions.AllowInvalidCertificates)
    Console.WriteLine("WARNING: FileTransferWorker:AllowInvalidCertificates is on. FTPS endpoints accept certificates that do not validate.");

return await host.RunMilvaionWorkerAsync();
