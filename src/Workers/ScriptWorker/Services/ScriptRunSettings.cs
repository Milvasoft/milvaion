using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using ScriptWorker.Jobs;
using ScriptWorker.Options;

namespace ScriptWorker.Services;

/// <summary>
/// Container settings of one run, after job data was checked against the worker's limits.
/// </summary>
public sealed record DockerRunSettings(string Image,
                                       ImagePullPolicy PullPolicy,
                                       string NetworkMode,
                                       long NanoCpus,
                                       long MemoryBytes,
                                       long PidsLimit,
                                       bool DropCapabilities,
                                       bool NoNewPrivileges,
                                       string User,
                                       bool KeepContainer);

/// <summary>
/// Checks job data against the worker's options and works out the settings of a run.
/// </summary>
public static class ScriptRunSettings
{
    /// <summary>
    /// Network mode for runs without network access.
    /// </summary>
    public const string NoNetwork = "none";

    /// <summary>
    /// Refuses a runner the worker does not allow.
    /// </summary>
    public static void EnsureRunnerAllowed(ScriptJobData data, ScriptWorkerOptions options)
    {
        if (!Enum.IsDefined(data.Runner))
            throw new PermanentJobException($"Runner '{data.Runner}' is not supported. Use Docker or Process.");

        if (data.Runner == ScriptRunnerKind.Process && !options.AllowProcessRunner)
            throw new PermanentJobException("This worker does not allow the Process runner (Script:AllowProcessRunner is off). Use the Docker runner.");
    }

    /// <summary>
    /// The timeout of a run in seconds, 0 for none.
    /// </summary>
    public static int ResolveTimeoutSeconds(ScriptJobData data, ScriptWorkerOptions options)
    {
        if (data.TimeoutSeconds < 0)
            throw new PermanentJobException("TimeoutSeconds cannot be negative.");

        if (options.MaxTimeoutSeconds > 0 && data.TimeoutSeconds > options.MaxTimeoutSeconds)
            throw new PermanentJobException($"TimeoutSeconds is {data.TimeoutSeconds}, more than the worker's limit of {options.MaxTimeoutSeconds}.");

        return data.TimeoutSeconds > 0 ? data.TimeoutSeconds : options.MaxTimeoutSeconds;
    }

    /// <summary>
    /// Settings of a container run.
    /// </summary>
    public static DockerRunSettings ResolveDocker(ScriptJobData data, ScriptWorkerOptions options, bool hasDependencies)
    {
        var docker = options.Docker ?? new DockerRunnerOptions();

        string image;

        if (!string.IsNullOrWhiteSpace(data.Image))
        {
            if (!docker.AllowCustomImages)
                throw new PermanentJobException("This worker does not allow custom images (Script:Docker:AllowCustomImages is off). Leave Image empty to use the worker's image for the language.");

            image = data.Image.Trim();

            if (!ContainerLimits.IsImageAllowed(image, docker.AllowedImagePrefixes))
                throw new PermanentJobException($"Image '{image}' is not allowed. Allowed prefixes: {string.Join(", ", docker.AllowedImagePrefixes)}.");
        }
        else if (docker.Images == null || !docker.Images.TryGetValue(data.Language, out image) || string.IsNullOrWhiteSpace(image))
        {
            throw new PermanentJobException($"No image is configured for {data.Language} (Script:Docker:Images:{data.Language}).");
        }

        image = ContainerLimits.NormalizeImage(image);

        var networkMode = data.NetworkEnabled && docker.AllowNetwork
            ? (string.IsNullOrWhiteSpace(docker.NetworkMode) ? "bridge" : docker.NetworkMode.Trim())
            : NoNetwork;

        if (hasDependencies && networkMode == NoNetwork)
            throw new PermanentJobException(docker.AllowNetwork
                ? "Installing dependencies needs network access; set NetworkEnabled to true."
                : "Installing dependencies needs network access, which this worker does not allow (Script:Docker:AllowNetwork is off).");

        var cpus = data.CpuLimit > 0 ? data.CpuLimit : docker.DefaultCpuLimit;

        if (data.CpuLimit < 0 || double.IsNaN(data.CpuLimit) || double.IsInfinity(data.CpuLimit))
            throw new PermanentJobException("CpuLimit must be a positive number of CPUs, or 0 for the worker's default.");

        if (docker.MaxCpuLimit > 0 && cpus > docker.MaxCpuLimit)
            throw new PermanentJobException($"CpuLimit {cpus} is more than the worker's limit of {docker.MaxCpuLimit}.");

        long memory = 0;
        var memoryText = string.IsNullOrWhiteSpace(data.MemoryLimit) ? docker.DefaultMemoryLimit : data.MemoryLimit;

        if (!string.IsNullOrWhiteSpace(memoryText) && !ContainerLimits.TryParseMemory(memoryText, out memory))
            throw new PermanentJobException($"MemoryLimit '{memoryText}' is not a size such as 512m or 2g.");

        if (!string.IsNullOrWhiteSpace(docker.MaxMemoryLimit) && ContainerLimits.TryParseMemory(docker.MaxMemoryLimit, out var maxMemory) && memory > maxMemory)
            throw new PermanentJobException($"MemoryLimit '{memoryText}' is more than the worker's limit of {docker.MaxMemoryLimit}.");

        return new DockerRunSettings(image,
                                     docker.PullPolicy,
                                     networkMode,
                                     ContainerLimits.ToNanoCpus(cpus),
                                     memory,
                                     Math.Max(0, docker.PidsLimit),
                                     docker.DropCapabilities,
                                     docker.NoNewPrivileges,
                                     string.IsNullOrWhiteSpace(docker.User) ? null : docker.User.Trim(),
                                     docker.KeepContainers);
    }

    /// <summary>
    /// Checks the worker's options; returns the problems found. The worker refuses to start if there are any.
    /// </summary>
    public static List<string> Validate(ScriptWorkerOptions options)
    {
        var errors = new List<string>();

        if (options == null)
            return ["The Script section is missing."];

        if (options.MaxLoggedLines < 0)
            errors.Add("Script:MaxLoggedLines cannot be negative.");

        if (options.MaxOutputBytes < 0)
            errors.Add("Script:MaxOutputBytes cannot be negative.");

        if (options.MaxInputBytes < 0)
            errors.Add("Script:MaxInputBytes cannot be negative.");

        if (options.MaxTimeoutSeconds < 0)
            errors.Add("Script:MaxTimeoutSeconds cannot be negative.");

        var docker = options.Docker;

        if (docker == null)
        {
            errors.Add("Script:Docker is missing.");
        }
        else
        {
            foreach (var language in Enum.GetValues<ScriptLanguage>())
            {
                if (docker.Images == null || !docker.Images.TryGetValue(language, out var image) || string.IsNullOrWhiteSpace(image))
                    errors.Add($"Script:Docker:Images:{language} is empty.");
            }

            if (docker.DefaultCpuLimit < 0 || docker.MaxCpuLimit < 0)
                errors.Add("Script:Docker CPU limits cannot be negative.");

            if (docker.MaxCpuLimit > 0 && docker.DefaultCpuLimit > docker.MaxCpuLimit)
                errors.Add("Script:Docker:DefaultCpuLimit is more than MaxCpuLimit.");

            long defaultMemory = 0, maxMemory = 0;

            if (!string.IsNullOrWhiteSpace(docker.DefaultMemoryLimit) && !ContainerLimits.TryParseMemory(docker.DefaultMemoryLimit, out defaultMemory))
                errors.Add($"Script:Docker:DefaultMemoryLimit '{docker.DefaultMemoryLimit}' is not a size such as 512m.");

            if (!string.IsNullOrWhiteSpace(docker.MaxMemoryLimit) && !ContainerLimits.TryParseMemory(docker.MaxMemoryLimit, out maxMemory))
                errors.Add($"Script:Docker:MaxMemoryLimit '{docker.MaxMemoryLimit}' is not a size such as 4g.");

            if (defaultMemory > 0 && maxMemory > 0 && defaultMemory > maxMemory)
                errors.Add("Script:Docker:DefaultMemoryLimit is more than MaxMemoryLimit.");

            if (!Enum.IsDefined(docker.PullPolicy))
                errors.Add($"Script:Docker:PullPolicy '{docker.PullPolicy}' is not IfNotPresent, Always or Never.");

            if (!string.IsNullOrWhiteSpace(docker.NetworkMode) && docker.NetworkMode.Trim() is "host")
                errors.Add("Script:Docker:NetworkMode 'host' would give scripts the Docker host's network; use a bridge network.");

            if (!string.IsNullOrWhiteSpace(docker.Endpoint) && !Uri.TryCreate(docker.Endpoint, UriKind.Absolute, out _))
                errors.Add($"Script:Docker:Endpoint '{docker.Endpoint}' is not an absolute URI such as unix:///var/run/docker.sock.");
        }

        if (options.AllowProcessRunner)
        {
            var process = options.Process;

            if (process == null)
            {
                errors.Add("Script:Process is missing.");
            }
            else
            {
                foreach (var tool in new[] { "python", "node", "npm", "pwsh", "bash", "sh", "dotnet" })
                {
                    if (process.Executables == null || !process.Executables.TryGetValue(tool, out var executable) || string.IsNullOrWhiteSpace(executable))
                        errors.Add($"Script:Process:Executables:{tool} is empty.");
                }

                if (string.IsNullOrWhiteSpace(process.ShellFileName))
                    errors.Add("Script:Process:ShellFileName is empty.");
            }
        }

        return errors;
    }
}
