using Docker.DotNet;
using Docker.DotNet.Models;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using ScriptWorker.Options;
using ScriptWorker.Services;
using System.Diagnostics;
using System.Net;

namespace ScriptWorker.Runners;

/// <summary>
/// Runs a script in a new container: copies the files in, starts the run script, streams the logs, reads the outputs
/// file back and removes the container.
/// </summary>
public class DockerScriptRunner(DockerClientFactory clientFactory)
{
    /// <summary>
    /// Folder of the run inside the container.
    /// </summary>
    public const string ContainerWorkDir = "/work";

    /// <summary>
    /// Runs <paramref name="plan"/> with <paramref name="settings"/>.
    /// </summary>
    public async Task<RunOutcome> RunAsync(ScriptPlan plan,
                                           DockerRunSettings settings,
                                           Guid occurrenceId,
                                           int maxOutputsFileBytes,
                                           OutputLineHandler onLine,
                                           RunnerLogHandler log,
                                           CancellationToken cancellationToken)
    {
        using var client = clientFactory.Create();

        await EnsureImageAsync(client, settings.Image, settings.PullPolicy, log, cancellationToken);

        var parameters = new CreateContainerParameters
        {
            Name = $"milvaion-script-{occurrenceId:N}-{Guid.NewGuid():N}"[..60],
            Image = settings.Image,
            Entrypoint = ["/bin/sh"],
            Cmd = [plan.PathOf(WorkDirArchive.RunScriptFile)],
            WorkingDir = plan.WorkDir,
            Env = [.. plan.Environment.Select(e => $"{e.Key}={e.Value}")],
            User = settings.User,
            Tty = false,
            AttachStdout = true,
            AttachStderr = true,
            Labels = new Dictionary<string, string>
            {
                ["milvaion.worker"] = "script",
                ["milvaion.occurrence"] = occurrenceId.ToString(),
            },
            HostConfig = new HostConfig
            {
                NetworkMode = settings.NetworkMode,
                NanoCPUs = settings.NanoCpus,
                Memory = settings.MemoryBytes,
                MemorySwap = settings.MemoryBytes > 0 ? settings.MemoryBytes : 0,
                PidsLimit = settings.PidsLimit > 0 ? settings.PidsLimit : null,
                CapDrop = settings.DropCapabilities ? ["ALL"] : null,
                SecurityOpt = settings.NoNewPrivileges ? ["no-new-privileges"] : null,
                Privileged = false,
                AutoRemove = false,
                Init = true,
            },
        };

        var created = await client.Containers.CreateContainerAsync(parameters, cancellationToken);
        var id = created.ID;
        var stopwatch = Stopwatch.StartNew();

        try
        {
            using (var archive = WorkDirArchive.Build(plan, ScriptPlanBuilder.RenderShellScript(plan)))
                await client.Containers.ExtractArchiveToContainerAsync(id, new CopyToContainerParameters { Path = "/" }, archive, cancellationToken);

            await client.Containers.StartContainerAsync(id, new ContainerStartParameters(), cancellationToken);

            var logs = StreamLogsAsync(client, id, onLine, cancellationToken);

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

            var outputs = await ReadFileAsync(client, id, plan.OutputsFile, maxOutputsFileBytes, log, cancellationToken);

            return new RunOutcome((int)wait.StatusCode, outputs, stopwatch.ElapsedMilliseconds);
        }
        finally
        {
            if (!settings.KeepContainer)
            {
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
                    log($"Could not remove container {id[..12]}: {ex.Message}");
                }
            }
            else
            {
                log($"Container {id[..12]} was kept (Script:Docker:KeepContainers is on).");
            }
        }
    }

    /// <summary>
    /// Pulls <paramref name="image"/> as the pull policy says.
    /// </summary>
    public static async Task EnsureImageAsync(IDockerClient client, string image, ImagePullPolicy policy, RunnerLogHandler log, CancellationToken cancellationToken)
    {
        if (policy != ImagePullPolicy.Always)
        {
            try
            {
                await client.Images.InspectImageAsync(image, cancellationToken);
                return;
            }
            catch (DockerApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                if (policy == ImagePullPolicy.Never)
                    throw new PermanentJobException($"Image '{image}' is not on the Docker host and the pull policy is Never.");
            }
        }

        log($"Pulling image {image}");

        try
        {
            await client.Images.CreateImageAsync(new ImagesCreateParameters { FromImage = image }, null, new Progress<JSONMessage>(), cancellationToken);
        }
        catch (DockerApiException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new PermanentJobException($"Image '{image}' could not be pulled: {ex.ResponseBody}");
        }
    }

    private static async Task StreamLogsAsync(IDockerClient client, string id, OutputLineHandler onLine, CancellationToken cancellationToken)
    {
        var stdout = new LineSplitter(line => onLine(line, false));
        var stderr = new LineSplitter(line => onLine(line, true));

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

    private static async Task<string> ReadFileAsync(IDockerClient client, string id, string path, int maxBytes, RunnerLogHandler log, CancellationToken cancellationToken)
    {
        try
        {
            var response = await client.Containers.GetArchiveFromContainerAsync(id, new ContainerPathStatParameters { Path = path }, false, cancellationToken);
            var stream = response.Stream;

            try
            {
                return await WorkDirArchive.ReadSingleFileAsync(stream, maxBytes, cancellationToken);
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
            return null;
        }
        catch (InvalidDataException ex)
        {
            log($"The outputs file was not read: {ex.Message}");
            return null;
        }
        catch (IOException ex)
        {
            // A broken copy stream loses the outputs, not the run: the script itself finished.
            log($"The outputs file was not read: {ex.Message}");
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
            // Already stopped or removed below.
        }
    }
}
