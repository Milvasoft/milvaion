using ScriptWorker.Jobs;

namespace ScriptWorker.Options;

/// <summary>
/// Configuration options for the Script Worker.
/// </summary>
/// <remarks>
/// A job runs inline code. By default it runs in a fresh container per run (the <c>Docker</c> runner), which is the
/// isolation boundary. The <c>Process</c> runner runs the code on the worker's own machine and is off unless
/// <see cref="AllowProcessRunner"/> is set.
/// </remarks>
public class ScriptWorkerOptions
{
    /// <summary>
    /// Configuration section key in appsettings.json.
    /// </summary>
    public const string SectionKey = "Script";

    /// <summary>
    /// Lets jobs use the <c>Process</c> runner, which runs the code directly on the worker's machine as the worker's
    /// user, with no container around it. Anyone who can create a job can then run anything that user can, so leave it
    /// off unless every job author is trusted. Default: false.
    /// </summary>
    public bool AllowProcessRunner { get; set; }

    /// <summary>
    /// Lets jobs install packages (pip for Python, npm for Node, NuGet for C#) before the code runs. Installing needs
    /// network access from the run. Default: true.
    /// </summary>
    public bool AllowDependencies { get; set; } = true;

    /// <summary>
    /// Folder the Process runner creates its per-run working folders in. Default: <c>fulow-scripts</c> under the
    /// system temp folder. Every run's folder is deleted when the run ends.
    /// </summary>
    public string WorkRoot { get; set; }

    /// <summary>
    /// Output lines written to the occurrence log per job; the rest are counted but not logged. Default: 1000.
    /// </summary>
    public int MaxLoggedLines { get; set; } = 1000;

    /// <summary>
    /// Most bytes the outputs of one run may take (output lines and the outputs file together). Outputs past it are
    /// dropped with a warning. Default: 1 MiB.
    /// </summary>
    public int MaxOutputBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Most bytes the code and the input files of one job may take together. Default: 10 MiB.
    /// </summary>
    public int MaxInputBytes { get; set; } = 10 * 1024 * 1024;

    /// <summary>
    /// Upper bound for a job's own TimeoutSeconds, in seconds. 0 = no bound (the consumer's ExecutionTimeoutSeconds
    /// still applies). Default: 0.
    /// </summary>
    public int MaxTimeoutSeconds { get; set; }

    /// <summary>
    /// Settings of the Docker runner.
    /// </summary>
    public DockerRunnerOptions Docker { get; set; } = new();

    /// <summary>
    /// Settings of the Process runner.
    /// </summary>
    public ProcessRunnerOptions Process { get; set; } = new();

    /// <summary>
    /// The folder the Process runner works in.
    /// </summary>
    public string GetWorkRoot() => string.IsNullOrWhiteSpace(WorkRoot) ? Path.Combine(Path.GetTempPath(), "fulow-scripts") : WorkRoot;
}

/// <summary>
/// Settings of the Docker runner, which starts one container per run.
/// </summary>
public class DockerRunnerOptions
{
    /// <summary>
    /// Docker Engine endpoint, e.g. <c>unix:///var/run/docker.sock</c>, <c>npipe://./pipe/docker_engine</c> or
    /// <c>tcp://docker-proxy:2375</c>. Default: empty, which uses <c>DOCKER_HOST</c> or the platform's default socket.
    /// </summary>
    public string Endpoint { get; set; }

    /// <summary>
    /// Image used per language. Defaults: python <c>python:3.13-slim</c>, node <c>node:24-slim</c>, powershell
    /// <c>mcr.microsoft.com/powershell:lts-ubuntu-22.04</c>, bash <c>bash:5</c>, sh <c>alpine:3.22</c>,
    /// csharp <c>mcr.microsoft.com/dotnet/sdk:10.0</c>. Every image needs <c>/bin/sh</c>.
    /// </summary>
    public Dictionary<ScriptLanguage, string> Images { get; set; } = new()
    {
        [ScriptLanguage.Python] = "python:3.13-slim",
        [ScriptLanguage.Node] = "node:24-slim",
        [ScriptLanguage.PowerShell] = "mcr.microsoft.com/powershell:lts-ubuntu-22.04",
        [ScriptLanguage.Bash] = "bash:5",
        [ScriptLanguage.Sh] = "alpine:3.22",
        [ScriptLanguage.CSharp] = "mcr.microsoft.com/dotnet/sdk:10.0",
        [ScriptLanguage.TypeScript] = "oven/bun:1-slim",
        [ScriptLanguage.Deno] = "denoland/deno:debian",
        [ScriptLanguage.Go] = "golang:1.26-alpine",
        [ScriptLanguage.Rust] = "rust:1-slim",
        [ScriptLanguage.Java] = "eclipse-temurin:25-jdk",
        [ScriptLanguage.Groovy] = "groovy:jdk21",
        [ScriptLanguage.Ruby] = "ruby:3.4-slim",
        [ScriptLanguage.Php] = "php:8.5-cli-alpine",
        [ScriptLanguage.Perl] = "perl:5-slim",
        [ScriptLanguage.Lua] = "nickblah/lua:5.4-alpine",
        [ScriptLanguage.R] = "rocker/r-ver:4",
        [ScriptLanguage.Julia] = "julia:1",
        [ScriptLanguage.Elixir] = "elixir:1.19-alpine",
        [ScriptLanguage.Nushell] = "ghcr.io/nushell/nushell:0.117.0-alpine",
        [ScriptLanguage.Ansible] = "alpine/ansible:latest",
    };

    /// <summary>
    /// Lets job data name its own image instead of the configured one. Default: false.
    /// </summary>
    public bool AllowCustomImages { get; set; }

    /// <summary>
    /// When <see cref="AllowCustomImages"/> is on, the prefixes an image of job data must start with, e.g.
    /// <c>registry.example.com/scripts/</c>. Empty = any image. Default: empty.
    /// </summary>
    public List<string> AllowedImagePrefixes { get; set; } = [];

    /// <summary>
    /// When images are pulled: <c>IfNotPresent</c> (default), <c>Always</c> or <c>Never</c>.
    /// </summary>
    public ImagePullPolicy PullPolicy { get; set; } = ImagePullPolicy.IfNotPresent;

    /// <summary>
    /// Whether runs may have network access. When false every run gets network mode <c>none</c>, and installing
    /// dependencies fails. Default: true.
    /// </summary>
    public bool AllowNetwork { get; set; } = true;

    /// <summary>
    /// Docker network runs with network access join. Default: <c>bridge</c>.
    /// </summary>
    public string NetworkMode { get; set; } = "bridge";

    /// <summary>
    /// CPUs a run gets when its job data sets none, e.g. 1 or 0.5. 0 = no limit. Default: 1.
    /// </summary>
    public double DefaultCpuLimit { get; set; } = 1;

    /// <summary>
    /// Most CPUs job data may ask for. 0 = no bound. Default: 4.
    /// </summary>
    public double MaxCpuLimit { get; set; } = 4;

    /// <summary>
    /// Memory a run gets when its job data sets none, e.g. <c>512m</c> or <c>2g</c>. Empty = no limit. Default: <c>512m</c>.
    /// </summary>
    public string DefaultMemoryLimit { get; set; } = "512m";

    /// <summary>
    /// Most memory job data may ask for. Empty = no bound. Default: <c>4g</c>.
    /// </summary>
    public string MaxMemoryLimit { get; set; } = "4g";

    /// <summary>
    /// Most processes in one run's container. 0 = no limit. Default: 512.
    /// </summary>
    public long PidsLimit { get; set; } = 512;

    /// <summary>
    /// Drops every Linux capability from the container. Default: true.
    /// </summary>
    public bool DropCapabilities { get; set; } = true;

    /// <summary>
    /// Sets <c>no-new-privileges</c>, so setuid programs in the image cannot gain privileges. Default: true.
    /// </summary>
    public bool NoNewPrivileges { get; set; } = true;

    /// <summary>
    /// User the code runs as inside the container, e.g. <c>1000:1000</c>. Empty = the image's user. Default: empty.
    /// </summary>
    public string User { get; set; }

    /// <summary>
    /// Keeps the container after the run for debugging instead of removing it. Default: false.
    /// </summary>
    public bool KeepContainers { get; set; }
}

/// <summary>
/// Settings of the Process runner, which runs the code on the worker's machine.
/// </summary>
public class ProcessRunnerOptions
{
    /// <summary>
    /// Program started for each tool. Keys: <c>python</c>, <c>node</c>, <c>npm</c>, <c>pwsh</c>, <c>bash</c>, <c>sh</c>,
    /// <c>dotnet</c>. Values are names on the PATH or full paths. Default: <c>python</c> is <c>python3</c>, the others
    /// their own name.
    /// </summary>
    public Dictionary<string, string> Executables { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["python"] = "python3",
        ["node"] = "node",
        ["npm"] = "npm",
        ["pwsh"] = "pwsh",
        ["bash"] = "bash",
        ["sh"] = "sh",
        ["dotnet"] = "dotnet",
        ["bun"] = "bun",
        ["deno"] = "deno",
        ["go"] = "go",
        ["rustc"] = "rustc",
        ["cargo"] = "cargo",
        ["java"] = "java",
        ["groovy"] = "groovy",
        ["ruby"] = "ruby",
        ["gem"] = "gem",
        ["php"] = "php",
        ["perl"] = "perl",
        ["lua"] = "lua",
        ["Rscript"] = "Rscript",
        ["julia"] = "julia",
        ["elixir"] = "elixir",
        ["nu"] = "nu",
        ["ansible-playbook"] = "ansible-playbook",
    };

    /// <summary>
    /// Shell that runs each line of a job's Commands. Default: <c>/bin/sh</c>.
    /// </summary>
    public string ShellFileName { get; set; } = "/bin/sh";

    /// <summary>
    /// Arguments put before each command line. Default: <c>-c</c>.
    /// </summary>
    public List<string> ShellArguments { get; set; } = ["-c"];

    /// <summary>
    /// Whether runs see the worker's environment variables (minus <see cref="InheritedVariableDenyList"/>). When false
    /// they see only <see cref="PassThroughVariables"/>, the job's variables and the Fulow ones. Default: false.
    /// </summary>
    public bool InheritEnvironment { get; set; }

    /// <summary>
    /// Variables passed on even when <see cref="InheritEnvironment"/> is false. Default: PATH, HOME, LANG and the temp
    /// and system folders.
    /// </summary>
    public List<string> PassThroughVariables { get; set; } =
    [
        "PATH", "HOME", "LANG", "LC_ALL", "TMPDIR", "TEMP", "TMP", "SystemRoot", "SystemDrive", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "ProgramData", "PATHEXT", "ComSpec"
    ];

    /// <summary>
    /// Inherited variables to withhold, as names or <c>*</c> wildcards (case-insensitive). The default keeps the
    /// worker's own settings and anything named like a credential away from scripts.
    /// </summary>
    public List<string> InheritedVariableDenyList { get; set; } =
    [
        "Worker__*", "ConnectionStrings__*", "Script__*", "Logging__*", "Serilog__*", "DOCKER_*",
        "*PASSWORD*", "*SECRET*", "*TOKEN*", "*APIKEY*", "*API_KEY*", "*CREDENTIAL*", "*PRIVATE_KEY*", "*ACCESS_KEY*"
    ];
}

/// <summary>
/// When container images are pulled.
/// </summary>
public enum ImagePullPolicy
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
