using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace ContainerWorker.Jobs;

/// <summary>
/// Job data for starting a container that keeps running, such as a headless browser, so that later steps of a workflow
/// can use it. The container is removed by <c>StopServiceContainerJob</c> or when its lifetime ends.
/// </summary>
/// <remarks>
/// Values in <see cref="Environment"/>, <see cref="Command"/>, <see cref="InputFiles"/> and
/// <see cref="RegistryCredentials"/> may hold <c>{{secret:name}}</c> references.
/// </remarks>
public class StartServiceContainerJobData
{
    /// <summary>
    /// Image to run, e.g. <c>chromedp/headless-shell:latest</c>.
    /// </summary>
    [Required]
    [Description("Image to run, e.g. chromedp/headless-shell:latest")]
    public string Image { get; set; }

    /// <summary>
    /// Port the service listens on inside the container, e.g. 9222 for a Chrome DevTools endpoint.
    /// </summary>
    [Required]
    [Description("Port the service listens on inside the container, e.g. 9222 for headless Chrome")]
    public int Port { get; set; }

    /// <summary>
    /// Replaces the image's entrypoint. One item per argument; empty keeps the image's.
    /// </summary>
    [Description("Entrypoint instead of the image's, one item per argument (optional)")]
    public List<string> Entrypoint { get; set; }

    /// <summary>
    /// Command. One item per argument; empty keeps the image's.
    /// </summary>
    [Description("Command, one item per argument (empty = image default)")]
    public List<string> Command { get; set; }

    /// <summary>
    /// Environment variables.
    /// </summary>
    [Description("Environment variables, e.g. { \"TOKEN\": \"{{secret:token}}\" }")]
    public Dictionary<string, string> Environment { get; set; }

    /// <summary>
    /// Files copied into the container before it starts, relative path to content.
    /// </summary>
    [Description("Files copied into the container before it starts, relative path -> content (under /milvaion/files by default)")]
    public Dictionary<string, string> InputFiles { get; set; }

    /// <summary>
    /// User to run as.
    /// </summary>
    [Description("User to run as, e.g. 1000:1000 (empty = image default)")]
    public string User { get; set; }

    /// <summary>
    /// When to pull the image.
    /// </summary>
    [DefaultValue(ContainerPullPolicy.IfNotPresent)]
    [Description("When to pull the image: IfNotPresent, Always or Never")]
    public ContainerPullPolicy PullPolicy { get; set; } = ContainerPullPolicy.IfNotPresent;

    /// <summary>
    /// Credentials for a private registry.
    /// </summary>
    [Description("Credentials for a private registry (use {{secret:name}} for the password)")]
    public RegistryCredentials RegistryCredentials { get; set; }

    /// <summary>
    /// Docker network to join; empty uses the worker's default.
    /// </summary>
    [Description("Docker network to join (empty = worker default; must be allowed by the worker). Put it on the network of the worker that will use it.")]
    public string Network { get; set; }

    /// <summary>
    /// CPUs for the container.
    /// </summary>
    [DefaultValue(0)]
    [Description("CPUs for the container, e.g. 0.5 or 2 (0 = worker default)")]
    public double CpuLimit { get; set; }

    /// <summary>
    /// Memory for the container.
    /// </summary>
    [Description("Memory for the container, e.g. 1g (empty = worker default)")]
    public string MemoryLimit { get; set; }

    /// <summary>
    /// How the job knows the service is up.
    /// </summary>
    [DefaultValue(ServiceReadyCheck.Tcp)]
    [Description("Tcp: wait until the port accepts connections; None: done as soon as the container runs")]
    public ServiceReadyCheck ReadyCheck { get; set; } = ServiceReadyCheck.Tcp;

    /// <summary>
    /// Seconds to wait for the service to come up before the job fails and the container is removed.
    /// </summary>
    [DefaultValue(60)]
    [Description("Seconds to wait for the port before the job fails and the container is removed (1 to 600)")]
    public int ReadyTimeoutSeconds { get; set; } = 60;

    /// <summary>
    /// Seconds the container may live before the worker removes it. 0 uses the worker's default.
    /// </summary>
    [DefaultValue(0)]
    [Description("Seconds before the worker removes the container even if no stop step runs (0 = worker default, at most the worker's maximum)")]
    public int LifetimeSeconds { get; set; }

    /// <summary>
    /// The same container as a <see cref="RunContainerJobData"/>, so the run planner checks it against the same rules.
    /// </summary>
    public RunContainerJobData ToRunData() => new()
    {
        Image = Image,
        Entrypoint = Entrypoint,
        Command = Command,
        Environment = Environment,
        InputFiles = InputFiles,
        User = User,
        PullPolicy = PullPolicy,
        RegistryCredentials = RegistryCredentials,
        NetworkEnabled = true,
        Network = Network,
        CpuLimit = CpuLimit,
        MemoryLimit = MemoryLimit,
    };
}

/// <summary>
/// How <c>StartServiceContainerJob</c> knows the service is up.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ServiceReadyCheck
{
    /// <summary>
    /// Wait until the port accepts a TCP connection.
    /// </summary>
    Tcp,

    /// <summary>
    /// Done once the container is running.
    /// </summary>
    None
}

/// <summary>
/// A started service container.
/// </summary>
public class StartServiceContainerResult
{
    /// <summary>
    /// Address of the service for other workers, e.g. <c>http://172.17.0.5:9222</c>. Pass it to the next step, for
    /// example as the <c>browserEndpoint</c> of a WebScrapeJob.
    /// </summary>
    public string Endpoint { get; set; }

    /// <summary>
    /// Host part of <see cref="Endpoint"/>.
    /// </summary>
    public string Host { get; set; }

    /// <summary>
    /// Port part of <see cref="Endpoint"/>.
    /// </summary>
    public int Port { get; set; }

    /// <summary>
    /// Id of the container; StopServiceContainerJob takes it.
    /// </summary>
    public string ContainerId { get; set; }

    /// <summary>
    /// Name of the container.
    /// </summary>
    public string ContainerName { get; set; }

    /// <summary>
    /// Image that runs.
    /// </summary>
    public string Image { get; set; }

    /// <summary>
    /// When the worker removes the container if no stop step did.
    /// </summary>
    public DateTimeOffset ExpiresAt { get; set; }
}

/// <summary>
/// Job data for removing a container that StartServiceContainerJob started.
/// </summary>
public class StopServiceContainerJobData
{
    /// <summary>
    /// Id or name of the container, e.g. <c>{{ steps.browser.result.containerId }}</c>.
    /// </summary>
    [Required]
    [Description("Id or name of the container, e.g. {{ steps.browser.result.containerId }}")]
    public string ContainerId { get; set; }
}

/// <summary>
/// Result of stopping a service container.
/// </summary>
public class StopServiceContainerResult
{
    /// <summary>
    /// Id of the container.
    /// </summary>
    public string ContainerId { get; set; }

    /// <summary>
    /// False when the container was already gone.
    /// </summary>
    public bool Removed { get; set; }
}
