using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ContainerWorker.Jobs;

/// <summary>
/// Job data for running a container to completion, like <c>docker run</c>.
/// </summary>
/// <remarks>
/// Values in <see cref="Environment"/>, <see cref="Command"/>, <see cref="InputFiles"/> and
/// <see cref="RegistryCredentials"/> may hold <c>{{secret:name}}</c> references; Milvaion puts the secret in only when
/// it sends the job to this worker.
/// </remarks>
[JobDataForm("container-run")]
public class RunContainerJobData
{
    /// <summary>
    /// Image to run, e.g. <c>alpine:3.22</c> or <c>registry.example.com/jobs/export:1.4</c>. Without a tag,
    /// <c>:latest</c> is used.
    /// </summary>
    [Required]
    [Description("Image to run, e.g. alpine:3.22 or registry.example.com/jobs/export:1.4")]
    public string Image { get; set; }

    /// <summary>
    /// Replaces the image's entrypoint. One item per argument; empty keeps the image's.
    /// </summary>
    [Description("Entrypoint instead of the image's, one item per argument (optional)")]
    public List<string> Entrypoint { get; set; }

    /// <summary>
    /// Command (arguments of the entrypoint). One item per argument; nothing is parsed by a shell. Empty keeps the image's.
    /// </summary>
    [Description("Command, one item per argument, e.g. [\"sh\", \"-c\", \"echo hello\"] (empty = image default)")]
    public List<string> Command { get; set; }

    /// <summary>
    /// Environment variables of the container.
    /// </summary>
    [Description("Environment variables, e.g. { \"API_TOKEN\": \"{{secret:api-token}}\" }")]
    public Dictionary<string, string> Environment { get; set; }

    /// <summary>
    /// Files copied into the container before it starts, by path relative to the worker's input folder
    /// (<c>/milvaion/files</c> by default).
    /// </summary>
    [Description("Files copied into the container before it starts, relative path -> content (under /milvaion/files by default)")]
    public Dictionary<string, string> InputFiles { get; set; }

    /// <summary>
    /// Host folders to mount, as <c>/host/path:/container/path</c> or <c>/host/path:/container/path:ro</c>. Only
    /// accepted if the worker allows host mounts, and only below its allowed host paths.
    /// </summary>
    [Description("Host folders to mount, host:container[:ro] (only if the worker allows host mounts)")]
    public List<string> Volumes { get; set; }

    /// <summary>
    /// Working directory inside the container. Empty = the image's.
    /// </summary>
    [Description("Working directory inside the container (empty = image default)")]
    public string WorkingDirectory { get; set; }

    /// <summary>
    /// User the container runs as, e.g. <c>1000:1000</c>. Empty = the image's.
    /// </summary>
    [Description("User to run as, e.g. 1000:1000 (empty = image default)")]
    public string User { get; set; }

    /// <summary>
    /// When the image is pulled.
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
    /// Whether the container may use the network.
    /// </summary>
    [DefaultValue(true)]
    [Description("Give the container network access")]
    public bool NetworkEnabled { get; set; } = true;

    /// <summary>
    /// Docker network to join instead of the worker's default. Must be one the worker allows.
    /// </summary>
    [Description("Docker network to join (empty = worker default; must be allowed by the worker)")]
    public string Network { get; set; }

    /// <summary>
    /// CPUs for the container, e.g. 0.5 or 2. 0 = the worker's default.
    /// </summary>
    [DefaultValue(0)]
    [Description("CPUs for the container, e.g. 0.5 or 2 (0 = worker default)")]
    public double CpuLimit { get; set; }

    /// <summary>
    /// Memory for the container, e.g. <c>256m</c> or <c>2g</c>. Empty = the worker's default.
    /// </summary>
    [Description("Memory for the container, e.g. 256m or 2g (empty = worker default)")]
    public string MemoryLimit { get; set; }

    /// <summary>
    /// Seconds the container may run before it is killed. 0 = only the job's execution timeout.
    /// </summary>
    [DefaultValue(0)]
    [Description("Seconds before the container is killed (0 = only the job's execution timeout)")]
    public int TimeoutSeconds { get; set; }

    /// <summary>
    /// Exit codes that mean success. Empty = 0.
    /// </summary>
    [Description("Exit codes that mean success (empty = [0])")]
    public List<int> SuccessExitCodes { get; set; }

    /// <summary>
    /// Path of a JSON file inside the container whose object becomes the job's outputs, e.g. <c>/milvaion/outputs.json</c>.
    /// Lines <c>::milvaion-output::{...}</c> on standard output are read as outputs either way.
    /// </summary>
    [Description("Path of a JSON file in the container read as outputs after the run, e.g. /milvaion/outputs.json (optional)")]
    public string OutputsFile { get; set; }
}

/// <summary>
/// Credentials for a container registry.
/// </summary>
public class RegistryCredentials
{
    /// <summary>
    /// Registry host, e.g. <c>registry.example.com</c>. Empty = Docker Hub.
    /// </summary>
    [Description("Registry host, e.g. registry.example.com (empty = Docker Hub)")]
    public string ServerAddress { get; set; }

    /// <summary>
    /// User name.
    /// </summary>
    [Description("User name")]
    public string Username { get; set; }

    /// <summary>
    /// Password or token. Use a secret reference.
    /// </summary>
    [Description("Password or token, e.g. {{secret:registry-token}}")]
    public string Password { get; set; }
}

/// <summary>
/// When the image is pulled.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ContainerPullPolicy
{
    /// <summary>
    /// Pull only when the image is not on the Docker host.
    /// </summary>
    IfNotPresent,

    /// <summary>
    /// Pull before every run.
    /// </summary>
    Always,

    /// <summary>
    /// Never pull; the run fails if the image is missing.
    /// </summary>
    Never
}

/// <summary>
/// Result of a container run.
/// </summary>
public class RunContainerResult
{
    /// <summary>
    /// Exit code of the container.
    /// </summary>
    public long ExitCode { get; set; }

    /// <summary>
    /// Values returned through <c>::milvaion-output::</c> lines or the outputs file.
    /// </summary>
    public Dictionary<string, JsonElement> Outputs { get; set; } = [];

    /// <summary>
    /// The end of the standard output.
    /// </summary>
    public string Output { get; set; }

    /// <summary>
    /// Image that ran.
    /// </summary>
    public string Image { get; set; }

    /// <summary>
    /// Id of the container (removed after the run unless the worker keeps containers).
    /// </summary>
    public string ContainerId { get; set; }

    /// <summary>
    /// How long the container ran.
    /// </summary>
    public long DurationMs { get; set; }
}
