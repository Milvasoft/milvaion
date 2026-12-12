using ContainerWorker.Options;
using ContainerWorker.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker;
using Milvasoft.Milvaion.Sdk.Worker.Options;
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

builder.Services.Configure<ContainerWorkerOptions>(builder.Configuration.GetSection(ContainerWorkerOptions.SectionKey));

builder.Services.AddSingleton<DockerClientFactory>();
builder.Services.AddSingleton<KubernetesClientFactory>();
builder.Services.AddHostedService<ServiceContainerReaper>();

// Register Worker SDK with auto job discovery and consumer registration
builder.Services.AddMilvaionWorkerWithJobs(builder.Configuration);

// Add health checks
builder.Services.AddFileHealthCheck(builder.Configuration);

// Build and run
var host = builder.Build();

// A broken configuration stops the worker here rather than failing every job.
var containerOptions = host.Services.GetRequiredService<IOptions<ContainerWorkerOptions>>().Value;
var errors = ContainerOptionsValidator.Validate(containerOptions);

if (errors.Count > 0)
    throw new InvalidOperationException("ContainerWorker configuration is invalid:" + Environment.NewLine + string.Join(Environment.NewLine, errors.Select(e => " - " + e)));

var docker = containerOptions.Docker;
var kubernetes = containerOptions.Kubernetes;

Console.WriteLine(docker.Enabled
    ? $"ContainerWorker: RunContainerJob on, Docker at {(string.IsNullOrWhiteSpace(docker.Endpoint) ? "the default endpoint" : docker.Endpoint)}, host mounts {(docker.AllowHostMounts ? "allowed" : "off")}"
    : "ContainerWorker: RunContainerJob off");

Console.WriteLine(kubernetes.Enabled
    ? $"ContainerWorker: Kubernetes on ({kubernetes.ConfigMode}), default namespace {kubernetes.DefaultNamespace}, run job {(kubernetes.AllowRunJob ? "on" : "off")}, raw manifests {(kubernetes.AllowRawJobManifest ? "on" : "off")}, apply {(kubernetes.AllowApply ? "on" : "off")}, rollout restart {(kubernetes.AllowRolloutRestart ? "on" : "off")}"
    : "ContainerWorker: Kubernetes jobs off");

if (docker.Enabled && docker.Services?.Enabled == true)
    Console.WriteLine($"ContainerWorker: service containers on, {(string.IsNullOrWhiteSpace(docker.Services.AdvertisedHost) ? "not published (reached on their Docker network)" : $"published on {docker.Services.PublishAddress}, advertised as {docker.Services.AdvertisedHost}")}, lifetime {docker.Services.DefaultLifetimeSeconds} s (max {docker.Services.MaxLifetimeSeconds} s), at most {docker.Services.MaxRunning} running");

if (docker.Enabled && docker.AllowHostMounts)
    Console.WriteLine($"WARNING: ContainerWorker:Docker:AllowHostMounts is on. Jobs can mount these host folders: {string.Join(", ", docker.AllowedHostPaths)}");

return await host.RunMilvaionWorkerAsync();
