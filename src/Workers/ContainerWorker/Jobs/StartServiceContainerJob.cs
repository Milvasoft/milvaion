using ContainerWorker.Options;
using ContainerWorker.Services;
using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ContainerWorker.Jobs;

/// <summary>
/// Starts a container that keeps running, such as a headless browser, waits until its port answers and returns its
/// address for the next steps. The container is removed by StopServiceContainerJob, or by the worker when its lifetime
/// ends (see <see cref="ServiceContainerReaper"/>).
/// </summary>
public class StartServiceContainerJob(IOptions<ContainerWorkerOptions> options, DockerClientFactory clientFactory) : IAsyncJobWithResult<StartServiceContainerJobData, StartServiceContainerResult>
{
    private readonly ContainerWorkerOptions _options = options.Value;

    public async Task<StartServiceContainerResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<StartServiceContainerJobData>() ?? throw new PermanentJobException("StartServiceContainerJobData is required but was null");
        var docker = _options.Docker ?? new DockerOptions();
        var services = docker.Services ?? new ServiceContainerOptions();
        var spec = ServiceContainers.Plan(data, docker);
        var run = spec.Run;
        var cancellationToken = context.CancellationToken;
        var portKey = $"{spec.Port}/tcp";

        using var client = clientFactory.Create();

        await EnsureCapacityAsync(client, services, cancellationToken);

        context.LogInformation($"Starting service container {run.Image} (port {spec.Port}, network: {run.NetworkMode}, lifetime {spec.LifetimeSeconds} s, {(spec.Publish ? $"published on {services.PublishAddress}" : "not published")})");

        await RunContainerJob.EnsureImageAsync(client, run, data.RegistryCredentials, context, cancellationToken);

        var expiresAt = DateTimeOffset.UtcNow.AddSeconds(spec.LifetimeSeconds);
        var name = $"milvaion-svc-{Guid.NewGuid():N}"[..25];

        var parameters = new CreateContainerParameters
        {
            Name = name,
            Image = run.Image,
            Entrypoint = run.Entrypoint,
            Cmd = run.Command,
            Env = run.Environment,
            WorkingDir = run.WorkingDirectory,
            User = run.User,
            Tty = false,
            ExposedPorts = new Dictionary<string, EmptyStruct> { [portKey] = default },
            Labels = ServiceContainers.Labels(context.OccurrenceId, expiresAt),
            HostConfig = new HostConfig
            {
                NetworkMode = run.NetworkMode,
                PortBindings = spec.Publish
                    ? new Dictionary<string, IList<PortBinding>> { [portKey] = [new PortBinding { HostIP = string.IsNullOrWhiteSpace(services.PublishAddress) ? "127.0.0.1" : services.PublishAddress.Trim(), HostPort = string.Empty }] }
                    : null,
                NanoCPUs = run.NanoCpus,
                Memory = run.MemoryBytes,
                MemorySwap = run.MemoryBytes > 0 ? run.MemoryBytes : 0,
                PidsLimit = run.PidsLimit > 0 ? run.PidsLimit : null,
                CapDrop = run.DropCapabilities ? ["ALL"] : null,
                SecurityOpt = run.NoNewPrivileges ? ["no-new-privileges"] : null,
                Privileged = false,
                AutoRemove = false,
                Init = true,
            },
        };

        var created = await client.Containers.CreateContainerAsync(parameters, cancellationToken);
        var id = created.ID;
        var started = false;

        try
        {
            if (run.InputFiles.Count > 0)
            {
                using var archive = ContainerRunPlanner.BuildInputArchive(run.InputFilesPath, run.InputFiles);
                await client.Containers.ExtractArchiveToContainerAsync(id, new CopyToContainerParameters { Path = "/" }, archive, cancellationToken);
            }

            await client.Containers.StartContainerAsync(id, new ContainerStartParameters(), cancellationToken);

            var inspect = await client.Containers.InspectContainerAsync(id, cancellationToken);
            var hostPort = inspect.NetworkSettings?.Ports != null && inspect.NetworkSettings.Ports.TryGetValue(portKey, out var bindings) ? bindings?.FirstOrDefault()?.HostPort : null;
            var address = AddressOf(inspect, run.NetworkMode);
            var (host, port, endpoint) = ServiceContainers.BuildEndpoint(spec, services, name, address, hostPort);

            if (spec.ReadyCheck == ServiceReadyCheck.Tcp)
                await WaitUntilReadyAsync(client, id, host, port, spec.ReadyTimeoutSeconds, cancellationToken);

            started = true;
            context.LogInformation($"Service container {id[..12]} is ready at {endpoint}; it is removed at {expiresAt:u} unless a stop step removes it first.");

            return new StartServiceContainerResult
            {
                Endpoint = endpoint,
                Host = host,
                Port = port,
                ContainerId = id,
                ContainerName = name,
                Image = run.Image,
                ExpiresAt = expiresAt,
            };
        }
        finally
        {
            if (!started)
                await RemoveQuietlyAsync(client, id);
        }
    }

    private static async Task EnsureCapacityAsync(IDockerClient client, ServiceContainerOptions services, CancellationToken cancellationToken)
    {
        if (services.MaxRunning <= 0)
            return;

        var running = await client.Containers.ListContainersAsync(new ContainersListParameters
        {
            All = false,
            Filters = new Dictionary<string, IDictionary<string, bool>> { ["label"] = new Dictionary<string, bool> { [$"{ServiceContainers.WorkerLabel}={ServiceContainers.ServiceValue}"] = true } },
        }, cancellationToken);

        // Not permanent: one of them may expire or be stopped before the retry.
        if (running.Count >= services.MaxRunning)
            throw new InvalidOperationException($"{running.Count} service containers are already running on this Docker host (ContainerWorker:Docker:Services:MaxRunning is {services.MaxRunning}).");
    }

    private static string AddressOf(ContainerInspectResponse inspect, string networkMode)
    {
        var networks = inspect.NetworkSettings?.Networks;

        if (networks == null || networks.Count == 0)
            return null;

        if (networks.TryGetValue(networkMode, out var named) && !string.IsNullOrWhiteSpace(named.IPAddress))
            return named.IPAddress;

        return networks.Values.Select(n => n.IPAddress).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a));
    }

    private static async Task WaitUntilReadyAsync(IDockerClient client, string id, string host, int port, int timeoutSeconds, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var state = (await client.Containers.InspectContainerAsync(id, cancellationToken)).State;

            if (state?.Running != true)
                throw new InvalidOperationException($"The service container stopped before its port answered (exit code {state?.ExitCode}).{await TailAsync(client, id)}");

            try
            {
                using var tcp = new TcpClient();
                using var attempt = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                attempt.CancelAfter(TimeSpan.FromSeconds(2));

                await tcp.ConnectAsync(host, port, attempt.Token);
                return;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                if (DateTime.UtcNow >= deadline)
                    throw new InvalidOperationException($"Port {port} at {host} did not answer within {timeoutSeconds} seconds. If this worker cannot reach that address, set ReadyCheck to None.{await TailAsync(client, id)}");

                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
            }
        }
    }

    /// <summary>
    /// The last lines of the container's output, to say why it did not come up.
    /// </summary>
    private static async Task<string> TailAsync(IDockerClient client, string id)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var stream = await client.Containers.GetContainerLogsAsync(id, new ContainerLogsParameters { ShowStdout = true, ShowStderr = true, Tail = "20" }, timeout.Token);
            var (stdout, stderr) = await stream.ReadOutputToEndAsync(timeout.Token);
            var text = (stdout + stderr).Trim();

            return text.Length == 0 ? string.Empty : $" Last output:\n{(text.Length > 4000 ? text[^4000..] : text)}";
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static async Task RemoveQuietlyAsync(IDockerClient client, string id)
    {
        try
        {
            await client.Containers.RemoveContainerAsync(id, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);
        }
        catch (Exception)
        {
            // The reaper removes it once it expires.
        }
    }
}

/// <summary>
/// Removes a container that StartServiceContainerJob started. Containers without its label are refused, so job data
/// cannot remove other containers of the Docker host.
/// </summary>
public class StopServiceContainerJob(IOptions<ContainerWorkerOptions> options, DockerClientFactory clientFactory) : IAsyncJobWithResult<StopServiceContainerJobData, StopServiceContainerResult>
{
    private readonly ContainerWorkerOptions _options = options.Value;

    public async Task<StopServiceContainerResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<StopServiceContainerJobData>() ?? throw new PermanentJobException("StopServiceContainerJobData is required but was null");

        if (_options.Docker?.Enabled != true)
            throw new PermanentJobException("Docker jobs are turned off on this worker (ContainerWorker:Docker:Enabled is false).");

        var reference = data.ContainerId?.Trim();

        if (string.IsNullOrEmpty(reference) || reference.Length > 128 || !reference.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.' or '-'))
            throw new PermanentJobException("ContainerId must be the id or name StartServiceContainerJob returned.");

        using var client = clientFactory.Create();

        ContainerInspectResponse inspect;

        try
        {
            inspect = await client.Containers.InspectContainerAsync(reference, context.CancellationToken);
        }
        catch (DockerContainerNotFoundException)
        {
            context.LogInformation($"Container {reference} was already gone.");
            return new StopServiceContainerResult { ContainerId = reference, Removed = false };
        }

        if (!ServiceContainers.IsServiceContainer(inspect.Config?.Labels))
            throw new PermanentJobException($"Container {reference} was not started by StartServiceContainerJob, so it is not removed.");

        try
        {
            await client.Containers.RemoveContainerAsync(inspect.ID, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, context.CancellationToken);
        }
        catch (DockerContainerNotFoundException)
        {
            return new StopServiceContainerResult { ContainerId = inspect.ID, Removed = false };
        }

        context.LogInformation($"Service container {inspect.ID[..12]} removed.");

        return new StopServiceContainerResult { ContainerId = inspect.ID, Removed = true };
    }
}
