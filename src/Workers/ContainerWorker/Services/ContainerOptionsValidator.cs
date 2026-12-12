using ContainerWorker.Options;

namespace ContainerWorker.Services;

/// <summary>
/// Checks the worker's options at startup; the worker refuses to start if there are problems.
/// </summary>
public static class ContainerOptionsValidator
{
    /// <summary>
    /// The problems found, empty if none.
    /// </summary>
    public static List<string> Validate(ContainerWorkerOptions options)
    {
        if (options == null)
            return ["The ContainerWorker section is missing."];

        var errors = new List<string>();

        if (options.MaxLoggedLines < 0)
            errors.Add("ContainerWorker:MaxLoggedLines cannot be negative.");

        if (options.MaxOutputBytes < 0)
            errors.Add("ContainerWorker:MaxOutputBytes cannot be negative.");

        if (options.MaxResultOutputChars < 0)
            errors.Add("ContainerWorker:MaxResultOutputChars cannot be negative.");

        var docker = options.Docker;

        if (docker?.Enabled == true)
        {
            if (!string.IsNullOrWhiteSpace(docker.Endpoint) && !Uri.TryCreate(docker.Endpoint, UriKind.Absolute, out _))
                errors.Add($"ContainerWorker:Docker:Endpoint '{docker.Endpoint}' is not an absolute URI such as unix:///var/run/docker.sock.");

            if (docker.DefaultCpuLimit < 0 || docker.MaxCpuLimit < 0)
                errors.Add("ContainerWorker:Docker CPU limits cannot be negative.");

            if (docker.MaxCpuLimit > 0 && docker.DefaultCpuLimit > docker.MaxCpuLimit)
                errors.Add("ContainerWorker:Docker:DefaultCpuLimit is more than MaxCpuLimit.");

            long defaultMemory = 0, maxMemory = 0;

            if (!string.IsNullOrWhiteSpace(docker.DefaultMemoryLimit) && !ContainerLimits.TryParseMemory(docker.DefaultMemoryLimit, out defaultMemory))
                errors.Add($"ContainerWorker:Docker:DefaultMemoryLimit '{docker.DefaultMemoryLimit}' is not a size such as 512m.");

            if (!string.IsNullOrWhiteSpace(docker.MaxMemoryLimit) && !ContainerLimits.TryParseMemory(docker.MaxMemoryLimit, out maxMemory))
                errors.Add($"ContainerWorker:Docker:MaxMemoryLimit '{docker.MaxMemoryLimit}' is not a size such as 4g.");

            if (defaultMemory > 0 && maxMemory > 0 && defaultMemory > maxMemory)
                errors.Add("ContainerWorker:Docker:DefaultMemoryLimit is more than MaxMemoryLimit.");

            var networks = new[] { docker.DefaultNetworkMode }.Concat(docker.AllowedNetworks ?? []);

            if (networks.Any(n => n?.Trim() == "host" || n?.Trim().StartsWith("container:", StringComparison.OrdinalIgnoreCase) == true))
                errors.Add("ContainerWorker:Docker networks cannot include 'host' or 'container:...'; they would share the host's or another container's network.");

            if (docker.AllowHostMounts)
            {
                if (docker.AllowedHostPaths is not { Count: > 0 })
                    errors.Add("ContainerWorker:Docker:AllowHostMounts is on but AllowedHostPaths is empty, so every mount would be refused.");
                else if (docker.AllowedHostPaths.Any(p => string.IsNullOrWhiteSpace(p) || !p.Trim().StartsWith('/') || p.Trim() == "/"))
                    errors.Add("ContainerWorker:Docker:AllowedHostPaths entries must be absolute folders other than '/'.");
            }

            if (!string.IsNullOrWhiteSpace(docker.InputFilesPath) && !docker.InputFilesPath.StartsWith('/'))
                errors.Add("ContainerWorker:Docker:InputFilesPath must be an absolute path.");

            var services = docker.Services;

            if (services?.Enabled == true)
            {
                if (services.DefaultLifetimeSeconds < 1 || services.MaxLifetimeSeconds < 1)
                    errors.Add("ContainerWorker:Docker:Services lifetimes must be at least 1 second.");
                else if (services.DefaultLifetimeSeconds > services.MaxLifetimeSeconds)
                    errors.Add("ContainerWorker:Docker:Services:DefaultLifetimeSeconds is more than MaxLifetimeSeconds.");

                if (services.MaxRunning < 0)
                    errors.Add("ContainerWorker:Docker:Services:MaxRunning cannot be negative (0 = no limit).");

                if (services.ReaperIntervalSeconds < 5)
                    errors.Add("ContainerWorker:Docker:Services:ReaperIntervalSeconds must be at least 5.");

                if (!string.IsNullOrWhiteSpace(services.AdvertisedHost) && Uri.CheckHostName(services.AdvertisedHost.Trim()) == UriHostNameType.Unknown)
                    errors.Add($"ContainerWorker:Docker:Services:AdvertisedHost '{services.AdvertisedHost}' is not a host name or IP address.");

                if (!string.IsNullOrWhiteSpace(services.PublishAddress) && !System.Net.IPAddress.TryParse(services.PublishAddress.Trim(), out _))
                    errors.Add($"ContainerWorker:Docker:Services:PublishAddress '{services.PublishAddress}' is not an IP address.");
            }
        }

        var kubernetes = options.Kubernetes;

        if (kubernetes?.Enabled == true)
        {
            if (!Enum.IsDefined(kubernetes.ConfigMode))
                errors.Add($"ContainerWorker:Kubernetes:ConfigMode '{kubernetes.ConfigMode}' is not Auto, InCluster or KubeConfig.");

            if (!string.IsNullOrWhiteSpace(kubernetes.DefaultNamespace) && !KubernetesManifests.IsValidName(kubernetes.DefaultNamespace.Trim()))
                errors.Add($"ContainerWorker:Kubernetes:DefaultNamespace '{kubernetes.DefaultNamespace}' is not a valid namespace name.");

            if (kubernetes.PollIntervalSeconds <= 0)
                errors.Add("ContainerWorker:Kubernetes:PollIntervalSeconds must be positive.");

            if (kubernetes.PodStartTimeoutSeconds <= 0)
                errors.Add("ContainerWorker:Kubernetes:PodStartTimeoutSeconds must be positive.");

            if (kubernetes.JobTtlSecondsAfterFinished < 0)
                errors.Add("ContainerWorker:Kubernetes:JobTtlSecondsAfterFinished cannot be negative.");

            if (string.IsNullOrWhiteSpace(kubernetes.FieldManager))
                errors.Add("ContainerWorker:Kubernetes:FieldManager is empty.");

            if (string.IsNullOrWhiteSpace(kubernetes.InputFilesPath) || !kubernetes.InputFilesPath.StartsWith('/'))
                errors.Add("ContainerWorker:Kubernetes:InputFilesPath must be an absolute path.");
        }

        return errors;
    }
}
