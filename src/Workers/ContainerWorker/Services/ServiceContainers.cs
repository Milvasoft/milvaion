using ContainerWorker.Jobs;
using ContainerWorker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Globalization;

namespace ContainerWorker.Services;

/// <summary>
/// A service container, after job data was checked against the worker's options.
/// </summary>
public sealed class ServiceContainerSpec
{
    /// <summary>The container itself, checked by the same rules as a run.</summary>
    public ContainerRunSpec Run { get; init; }

    /// <summary>Port the service listens on inside the container.</summary>
    public int Port { get; init; }

    /// <summary>Whether the port is published on the Docker host.</summary>
    public bool Publish { get; init; }

    /// <summary>How readiness is checked.</summary>
    public ServiceReadyCheck ReadyCheck { get; init; }

    /// <summary>Seconds to wait for readiness.</summary>
    public int ReadyTimeoutSeconds { get; init; }

    /// <summary>Seconds the container lives.</summary>
    public int LifetimeSeconds { get; init; }
}

/// <summary>
/// Rules of containers that keep running for later steps: checking job data, the endpoint other workers use, and the
/// labels that let any instance of the worker find and remove expired ones.
/// </summary>
public static class ServiceContainers
{
    /// <summary>Label every container of this worker carries.</summary>
    public const string WorkerLabel = "milvaion.worker";

    /// <summary>Value of <see cref="WorkerLabel"/> on service containers.</summary>
    public const string ServiceValue = "container-service";

    /// <summary>Label holding the Unix time the container expires at.</summary>
    public const string ExpiresLabel = "milvaion.expires";

    /// <summary>Label holding the occurrence that started the container.</summary>
    public const string OccurrenceLabel = "milvaion.occurrence";

    /// <summary>
    /// Checks the job data and builds the spec.
    /// </summary>
    public static ServiceContainerSpec Plan(StartServiceContainerJobData data, DockerOptions options)
    {
        if (data == null)
            throw new PermanentJobException("Job data is required.");

        options ??= new DockerOptions();
        var services = options.Services ?? new ServiceContainerOptions();

        if (options.Enabled && !services.Enabled)
            throw new PermanentJobException("Service containers are turned off on this worker (ContainerWorker:Docker:Services:Enabled is false).");

        if (data.Port is < 1 or > 65535)
            throw new PermanentJobException("Port must be between 1 and 65535.");

        if (data.ReadyTimeoutSeconds is < 1 or > 600)
            throw new PermanentJobException("ReadyTimeoutSeconds must be between 1 and 600.");

        if (!Enum.IsDefined(data.ReadyCheck))
            throw new PermanentJobException($"ReadyCheck '{data.ReadyCheck}' is not Tcp or None.");

        var lifetime = ResolveLifetime(data.LifetimeSeconds, services);
        var run = ContainerRunPlanner.Plan(data.ToRunData(), options);

        if (run.NetworkMode == ContainerRunPlanner.NoNetwork)
            throw new PermanentJobException("A service container needs network access, which this worker does not allow (ContainerWorker:Docker:AllowNetwork is off).");

        return new ServiceContainerSpec
        {
            Run = run,
            Port = data.Port,
            Publish = !string.IsNullOrWhiteSpace(services.AdvertisedHost),
            ReadyCheck = data.ReadyCheck,
            ReadyTimeoutSeconds = data.ReadyTimeoutSeconds,
            LifetimeSeconds = lifetime,
        };
    }

    /// <summary>
    /// Seconds the container lives: the job's own, the worker's default when it sets none, refused above the maximum.
    /// </summary>
    public static int ResolveLifetime(int requested, ServiceContainerOptions services)
    {
        services ??= new ServiceContainerOptions();

        if (requested < 0)
            throw new PermanentJobException("LifetimeSeconds cannot be negative.");

        var max = services.MaxLifetimeSeconds > 0 ? services.MaxLifetimeSeconds : 3600;

        if (requested == 0)
            return Math.Min(services.DefaultLifetimeSeconds > 0 ? services.DefaultLifetimeSeconds : 900, max);

        if (requested > max)
            throw new PermanentJobException($"LifetimeSeconds {requested} is more than this worker allows ({max}, ContainerWorker:Docker:Services:MaxLifetimeSeconds).");

        return requested;
    }

    /// <summary>
    /// The address other workers use. Published: the advertised host and the port Docker chose on the host. Otherwise the
    /// container's address on its network, or its name when Docker reported no address.
    /// </summary>
    public static (string Host, int Port, string Endpoint) BuildEndpoint(ServiceContainerSpec spec, ServiceContainerOptions services, string containerName, string containerAddress, string hostPort)
    {
        string host;
        int port;

        if (spec.Publish)
        {
            if (!int.TryParse(hostPort, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535)
                throw new InvalidOperationException($"Docker did not report a host port for {spec.Port}/tcp.");

            host = services.AdvertisedHost.Trim();
        }
        else
        {
            host = string.IsNullOrWhiteSpace(containerAddress) ? containerName : containerAddress.Trim();
            port = spec.Port;
        }

        var formatted = host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host;

        return (host, port, $"http://{formatted}:{port.ToString(CultureInfo.InvariantCulture)}");
    }

    /// <summary>
    /// Labels of a new service container.
    /// </summary>
    public static Dictionary<string, string> Labels(Guid occurrenceId, DateTimeOffset expiresAt) => new()
    {
        [WorkerLabel] = ServiceValue,
        [OccurrenceLabel] = occurrenceId.ToString(),
        [ExpiresLabel] = expiresAt.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// Whether the labels are those of a service container.
    /// </summary>
    public static bool IsServiceContainer(IDictionary<string, string> labels)
        => labels != null && labels.TryGetValue(WorkerLabel, out var value) && value == ServiceValue;

    /// <summary>
    /// Whether a service container has outlived its lifetime. One without a readable expiry counts as expired, since
    /// nothing else would ever remove it.
    /// </summary>
    public static bool IsExpired(IDictionary<string, string> labels, DateTimeOffset now)
    {
        if (!IsServiceContainer(labels))
            return false;

        if (!labels.TryGetValue(ExpiresLabel, out var value) || !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
            return true;

        return DateTimeOffset.FromUnixTimeSeconds(seconds) <= now;
    }
}
