using ContainerWorker.Options;
using ContainerWorker.Services;
using Docker.DotNet;
using Docker.DotNet.Models;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Diagnostics;
using System.Net;

namespace ContainerWorker.Jobs;

/// <summary>
/// Runs a container to completion through the Docker Engine, like <c>docker run</c>: pulls the image as the pull policy
/// says, copies input files in, streams the logs into the occurrence log, and turns the exit code into success or failure.
/// The container is removed afterwards.
/// </summary>
public class RunContainerJob(IOptions<ContainerWorkerOptions> options, DockerClientFactory clientFactory) : IAsyncJobWithResult<RunContainerJobData, RunContainerResult>
{
    private readonly ContainerWorkerOptions _options = options.Value;

    public async Task<RunContainerResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetRequiredData<RunContainerJobData>();
        var spec = ContainerRunPlanner.Plan(data, _options.Docker);
        var output = new OutputLogger(context, _options.MaxLoggedLines, _options.MaxOutputBytes, _options.MaxResultOutputChars);

        using var timeout = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, timeout.Token);

        if (spec.TimeoutSeconds > 0)
            timeout.CancelAfter(TimeSpan.FromSeconds(spec.TimeoutSeconds));

        var cancellationToken = linked.Token;

        using var client = clientFactory.Create();

        // Arguments and environment values can carry secrets, so only the image and the shape of the run are logged.
        context.LogInformation($"Running container {spec.Image} (network: {spec.NetworkMode}, {spec.InputFiles.Count} input file(s), {spec.Mounts.Count} mount(s))");

        try
        {
            await EnsureImageAsync(client, spec, data.RegistryCredentials, context, cancellationToken);

            var parameters = new CreateContainerParameters
            {
                Name = $"milvaion-run-{context.OccurrenceId:N}-{Guid.NewGuid():N}"[..57],
                Image = spec.Image,
                Entrypoint = spec.Entrypoint,
                Cmd = spec.Command,
                Env = spec.Environment,
                WorkingDir = spec.WorkingDirectory,
                User = spec.User,
                Tty = false,
                AttachStdout = true,
                AttachStderr = true,
                Labels = new Dictionary<string, string>
                {
                    ["milvaion.worker"] = "container",
                    ["milvaion.occurrence"] = context.OccurrenceId.ToString(),
                },
                HostConfig = new HostConfig
                {
                    NetworkMode = spec.NetworkMode,
                    Binds = spec.Mounts.Count > 0 ? [.. spec.Mounts.Select(m => m.ToString())] : null,
                    NanoCPUs = spec.NanoCpus,
                    Memory = spec.MemoryBytes,
                    MemorySwap = spec.MemoryBytes > 0 ? spec.MemoryBytes : 0,
                    PidsLimit = spec.PidsLimit > 0 ? spec.PidsLimit : null,
                    CapDrop = spec.DropCapabilities ? ["ALL"] : null,
                    SecurityOpt = spec.NoNewPrivileges ? ["no-new-privileges"] : null,
                    Privileged = false,
                    AutoRemove = false,
                    Init = true,
                },
            };

            var created = await client.Containers.CreateContainerAsync(parameters, cancellationToken);
            var id = created.ID;

            try
            {
                if (spec.InputFiles.Count > 0)
                {
                    using var archive = ContainerRunPlanner.BuildInputArchive(spec.InputFilesPath, spec.InputFiles);
                    await client.Containers.ExtractArchiveToContainerAsync(id, new CopyToContainerParameters { Path = "/" }, archive, cancellationToken);
                }

                var stopwatch = Stopwatch.StartNew();

                await client.Containers.StartContainerAsync(id, new ContainerStartParameters(), cancellationToken);

                var logs = StreamLogsAsync(client, id, output, cancellationToken);

                ContainerWaitResponse wait;

                try
                {
                    wait = await client.Containers.WaitContainerAsync(id, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    await KillQuietlyAsync(client, id);
                    throw;
                }

                await logs;
                stopwatch.Stop();

                if (spec.OutputsFile != null)
                {
                    var content = await ReadFileAsync(client, id, spec.OutputsFile, _options.MaxOutputBytes, context, cancellationToken);

                    if (content != null)
                        output.CaptureFile(content);
                }

                output.LogSkipped();
                context.LogInformation($"Container exited with code {wait.StatusCode} after {stopwatch.ElapsedMilliseconds} ms");

                if (!spec.SuccessExitCodes.Contains(wait.StatusCode))
                {
                    var message = $"Container {spec.Image} exited with code {wait.StatusCode}.";
                    var stderr = output.StandardErrorTail;

                    if (!string.IsNullOrWhiteSpace(stderr))
                        message += $" Error output:\n{stderr}";

                    throw new ContainerFailedException(message, wait.StatusCode);
                }

                return new RunContainerResult
                {
                    ExitCode = wait.StatusCode,
                    Outputs = output.Outputs.ToDictionary(),
                    Output = output.StandardOutputTail,
                    Image = spec.Image,
                    ContainerId = id,
                    DurationMs = stopwatch.ElapsedMilliseconds,
                };
            }
            finally
            {
                await RemoveAsync(client, id, context);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !context.CancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The container did not finish within {spec.TimeoutSeconds} seconds and was killed.");
        }
    }

    private async Task RemoveAsync(IDockerClient client, string id, IJobContext context)
    {
        if (_options.Docker.KeepContainers)
        {
            context.LogInformation($"Container {id[..12]} was kept (ContainerWorker:Docker:KeepContainers is on).");
            return;
        }

        try
        {
            await client.Containers.RemoveContainerAsync(id, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None);
        }
        catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            // Already gone.
        }
        catch (Exception ex)
        {
            context.LogWarning($"Could not remove container {id[..12]}: {ex.Message}");
        }
    }

    internal static async Task EnsureImageAsync(IDockerClient client, ContainerRunSpec spec, RegistryCredentials credentials, IJobContext context, CancellationToken cancellationToken)
    {
        if (spec.PullPolicy != ContainerPullPolicy.Always)
        {
            try
            {
                await client.Images.InspectImageAsync(spec.Image, cancellationToken);
                return;
            }
            catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                if (spec.PullPolicy == ContainerPullPolicy.Never)
                    throw new PermanentJobException($"Image '{spec.Image}' is not on the Docker host and the pull policy is Never.");
            }
        }

        context.LogInformation($"Pulling image {spec.Image}");

        AuthConfig auth = null;

        if (credentials != null && !string.IsNullOrEmpty(credentials.Username))
        {
            auth = new AuthConfig
            {
                Username = credentials.Username,
                Password = credentials.Password,
                ServerAddress = string.IsNullOrWhiteSpace(credentials.ServerAddress) ? null : credentials.ServerAddress.Trim(),
            };
        }

        try
        {
            await client.Images.CreateImageAsync(new ImagesCreateParameters { FromImage = spec.Image }, auth, new Progress<JSONMessage>(), cancellationToken);
        }
        catch (DockerApiException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            // The response body names the image and registry, not the credentials.
            throw new PermanentJobException($"Image '{spec.Image}' could not be pulled ({(int)ex.StatusCode}): {ex.ResponseBody}");
        }
    }

    private static async Task StreamLogsAsync(IDockerClient client, string id, OutputLogger output, CancellationToken cancellationToken)
    {
        var stdout = new LineSplitter(line => output.OnLine(line, false));
        var stderr = new LineSplitter(line => output.OnLine(line, true));

        using var stream = await client.Containers.GetContainerLogsAsync(id, new ContainerLogsParameters { Follow = true, ShowStdout = true, ShowStderr = true }, cancellationToken);

        var buffer = new byte[16 * 1024];

        while (true)
        {
            var read = await stream.ReadOutputAsync(buffer, 0, buffer.Length, cancellationToken);

            if (read.EOF)
                break;

            if (read.Target == MultiplexedStream.TargetStream.StandardError)
                stderr.Append(buffer, 0, read.Count);
            else
                stdout.Append(buffer, 0, read.Count);
        }

        stdout.Flush();
        stderr.Flush();
    }

    private static async Task<string> ReadFileAsync(IDockerClient client, string id, string path, int maxBytes, IJobContext context, CancellationToken cancellationToken)
    {
        try
        {
            var response = await client.Containers.GetArchiveFromContainerAsync(id, new ContainerPathStatParameters { Path = path }, false, cancellationToken);

            var stream = response.Stream;

            try
            {
                return await ContainerRunPlanner.ReadSingleFileAsync(stream, maxBytes, cancellationToken);
            }
            finally
            {
                // Closing the chunked response can read past its end as well; the outputs are already read by then.
                try
                {
                    await stream.DisposeAsync();
                }
                catch (IOException)
                {
                }
            }
        }
        catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            context.LogWarning($"The outputs file {path} does not exist.");
            return null;
        }
        catch (InvalidDataException ex)
        {
            context.LogWarning($"The outputs file was not read: {ex.Message}");
            return null;
        }
        catch (IOException ex)
        {
            context.LogWarning($"The outputs file could not be copied from the container: {ex.Message}");
            return null;
        }
    }

    private static async Task KillQuietlyAsync(IDockerClient client, string id)
    {
        try
        {
            await client.Containers.KillContainerAsync(id, new ContainerKillParameters(), CancellationToken.None);
        }
        catch (Exception)
        {
            // Already stopped, or removed below.
        }
    }
}
