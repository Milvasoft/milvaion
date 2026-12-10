using CloudJobsWorker.Jobs;
using CloudJobsWorker.Options;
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

// Bind and check the cloud jobs options before anything connects
builder.Services.Configure<CloudJobsWorkerOptions>(builder.Configuration.GetSection(CloudJobsWorkerOptions.SectionKey));

var cloudOptions = builder.Configuration.GetSection(CloudJobsWorkerOptions.SectionKey).Get<CloudJobsWorkerOptions>() ?? new CloudJobsWorkerOptions();
var problems = cloudOptions.Validate();

if (problems.Count > 0)
    throw new InvalidOperationException($"Invalid {CloudJobsWorkerOptions.SectionKey} configuration:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");

// Connection names become drop-downs in the job form (must be before AddMilvaionWorkerWithJobs)
JobDataTypeHelper.RegisterDynamicEnumValues(AwsLambdaInvokeJobData.ConnectionsKey, cloudOptions.Aws.Keys);
JobDataTypeHelper.RegisterDynamicEnumValues(GcpCloudRunJobExecuteJobData.ConnectionsKey, cloudOptions.Gcp.Keys);
JobDataTypeHelper.RegisterDynamicEnumValues(AzureContainerAppsJobStartJobData.ConnectionsKey, cloudOptions.Azure.Keys);
JobDataTypeHelper.RegisterDynamicEnumValues(DatabricksRunJobData.ConnectionsKey, cloudOptions.Databricks.Keys);
JobDataTypeHelper.RegisterDynamicEnumValues(AzureFunctionInvokeJobData.ConnectionsKey, cloudOptions.AzureFunctions.Keys);

// REST calls (Databricks, Azure Resource Manager, Azure Functions)
builder.Services.AddHttpClient(CloudHttp.ClientName, client => client.Timeout = Timeout.InfiniteTimeSpan)
                .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
                {
                    PooledConnectionLifetime = TimeSpan.FromMinutes(2),
                    AutomaticDecompression = System.Net.DecompressionMethods.All
                });

// Register Worker SDK with auto job discovery and consumer registration
builder.Services.AddMilvaionWorkerWithJobs(builder.Configuration);

// Add health checks
builder.Services.AddFileHealthCheck(builder.Configuration);

// Build and run
var host = builder.Build();

if (cloudOptions.AllowInlineConnections)
    Console.WriteLine("WARNING: CloudJobsWorker:AllowInlineConnections is true. Jobs can bring their own cloud credentials, Databricks hosts and function URLs.");

return await host.RunMilvaionWorkerAsync();
