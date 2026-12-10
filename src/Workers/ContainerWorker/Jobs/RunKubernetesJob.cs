using ContainerWorker.Options;
using ContainerWorker.Services;
using k8s;
using k8s.Autorest;
using k8s.Models;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Diagnostics;
using System.Net;

namespace ContainerWorker.Jobs;

/// <summary>
/// Creates a Kubernetes batch Job, streams the logs of its pods into the occurrence log, waits until it completes or
/// fails, and deletes it (with its pods and input-file ConfigMap) unless the job data keeps it.
/// </summary>
public class RunKubernetesJob(IOptions<ContainerWorkerOptions> options, KubernetesClientFactory clientFactory) : IAsyncJobWithResult<RunKubernetesJobData, RunKubernetesJobResult>
{
    private static readonly HashSet<string> _fatalWaitingReasons = new(StringComparer.Ordinal)
    {
        "InvalidImageName", "CreateContainerConfigError", "CreateContainerError", "ErrImageNeverPull",
    };

    private readonly ContainerWorkerOptions _options = options.Value;

    public async Task<RunKubernetesJobResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<RunKubernetesJobData>() ?? throw new PermanentJobException("RunKubernetesJobData is required but was null");
        var k8sOptions = _options.Kubernetes;

        if (!k8sOptions.AllowRunJob)
            throw new PermanentJobException("RunKubernetesJob is turned off on this worker (ContainerWorker:Kubernetes:AllowRunJob is false).");

        var client = clientFactory.Get();
        var ns = KubernetesManifests.ResolveNamespace(data.Namespace, k8sOptions);
        var name = KubernetesManifests.GenerateJobName(data.NamePrefix, context.OccurrenceId);
        var hasFiles = data.InputFiles is { Count: > 0 } && string.IsNullOrWhiteSpace(data.Manifest);
        var configMapName = hasFiles ? name + "-files" : null;

        // Built before anything is created, so invalid job data fails without leaving objects behind.
        var jobJson = KubernetesManifests.BuildJob(data, k8sOptions, name, ns, context.OccurrenceId, configMapName);
        var configMapJson = hasFiles ? KubernetesManifests.BuildInputFilesConfigMap(data.InputFiles, configMapName, ns, context.OccurrenceId) : null;
        var job = KubernetesJson.Deserialize<V1Job>(jobJson.ToJsonString());
        var containerName = job.Spec.Template.Spec.Containers[0].Name;

        var output = new OutputLogger(context, _options.MaxLoggedLines, _options.MaxOutputBytes, _options.MaxResultOutputChars);
        var cancellationToken = context.CancellationToken;
        var result = new RunKubernetesJobResult { JobName = name, Namespace = ns };
        var stopwatch = Stopwatch.StartNew();

        context.LogInformation($"Creating Job {ns}/{name}{(string.IsNullOrWhiteSpace(data.Manifest) ? $" with image {data.Image}" : " from the raw manifest")}");

        V1Job created;

        try
        {
            created = await client.BatchV1.CreateNamespacedJobAsync(job, ns, fieldManager: k8sOptions.FieldManager, cancellationToken: cancellationToken);
        }
        catch (HttpOperationException ex) when (ex.Response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
        {
            throw new PermanentJobException($"The Job could not be created ({(int)ex.Response.StatusCode}): {ex.Response.Content}");
        }

        var succeeded = false;

        try
        {
            if (configMapJson != null)
            {
                // Owned by the Job, so Kubernetes deletes it with the Job even if the worker does not.
                var configMap = KubernetesJson.Deserialize<V1ConfigMap>(configMapJson.ToJsonString());
                configMap.Metadata.OwnerReferences = [new V1OwnerReference { ApiVersion = "batch/v1", Kind = "Job", Name = name, Uid = created.Metadata.Uid, BlockOwnerDeletion = false, Controller = false }];

                await client.CoreV1.CreateNamespacedConfigMapAsync(configMap, ns, fieldManager: k8sOptions.FieldManager, cancellationToken: cancellationToken);
            }

            await WatchAsync(client, ns, name, containerName, output, result, context, cancellationToken);

            succeeded = true;
        }
        finally
        {
            stopwatch.Stop();

            if (data.DeleteOnCompletion || !succeeded && cancellationToken.IsCancellationRequested)
                await DeleteJobAsync(client, ns, name, configMapName, context);
        }

        output.LogSkipped();

        result.Outputs = output.Outputs.ToDictionary();
        result.Output = output.StandardOutputTail;
        result.DurationMs = stopwatch.ElapsedMilliseconds;

        return result;
    }

    private async Task WatchAsync(IKubernetes client, string ns, string name, string containerName, OutputLogger output, RunKubernetesJobResult result, IJobContext context, CancellationToken cancellationToken)
    {
        var k8sOptions = _options.Kubernetes;
        var poll = TimeSpan.FromSeconds(Math.Max(1, k8sOptions.PollIntervalSeconds));
        var podStartTimeout = TimeSpan.FromSeconds(Math.Max(1, k8sOptions.PodStartTimeoutSeconds));
        var streamed = new HashSet<string>(StringComparer.Ordinal);
        var pendingSince = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        while (true)
        {
            var pods = await client.CoreV1.ListNamespacedPodAsync(ns, labelSelector: $"job-name={name}", cancellationToken: cancellationToken);

            foreach (var pod in pods.Items.OrderBy(p => p.Metadata.CreationTimestamp))
            {
                var podName = pod.Metadata.Name;

                if (streamed.Contains(podName))
                    continue;

                if (!result.Pods.Contains(podName))
                {
                    result.Pods.Add(podName);
                    context.LogInformation($"Pod {podName} created");
                }

                if (pod.Status?.Phase == "Pending")
                {
                    var waiting = pod.Status.ContainerStatuses?.Select(s => s.State?.Waiting).FirstOrDefault(w => w != null);

                    if (waiting != null && _fatalWaitingReasons.Contains(waiting.Reason ?? string.Empty))
                        throw new PermanentJobException($"Pod {podName} cannot start: {waiting.Reason}: {waiting.Message}");

                    var since = pendingSince.TryGetValue(podName, out var first) ? first : pendingSince[podName] = DateTime.UtcNow;

                    if (DateTime.UtcNow - since > podStartTimeout)
                        throw new ContainerFailedException($"Pod {podName} did not start within {podStartTimeout.TotalSeconds:0} seconds{(waiting != null ? $": {waiting.Reason}: {waiting.Message}" : string.Empty)}.");

                    continue;
                }

                // Running or finished: follow the logs until the container ends.
                await StreamPodLogsAsync(client, ns, podName, containerName, output, context, cancellationToken);
                streamed.Add(podName);

                result.ExitCode = await ReadExitCodeAsync(client, ns, podName, containerName, cancellationToken) ?? result.ExitCode;
            }

            var job = await client.BatchV1.ReadNamespacedJobStatusAsync(name, ns, cancellationToken: cancellationToken);
            var conditions = job.Status?.Conditions ?? [];

            var failed = conditions.FirstOrDefault(c => c.Type == "Failed" && c.Status == "True");

            if (failed != null)
            {
                var message = $"Job {ns}/{name} failed: {failed.Reason}{(string.IsNullOrWhiteSpace(failed.Message) ? string.Empty : ": " + failed.Message)}.";

                if (result.ExitCode != null)
                    message += $" Last exit code: {result.ExitCode}.";

                // Pod logs mix standard output and error, so the end of the log is the best clue.
                var tail = output.StandardOutputTail;

                if (!string.IsNullOrWhiteSpace(tail))
                    message += $" Last output:\n{(tail.Length > 2048 ? tail[^2048..] : tail)}";

                throw new ContainerFailedException(message, result.ExitCode);
            }

            if (conditions.Any(c => c.Type == "Complete" && c.Status == "True"))
            {
                // Logs of pods that finished between two polls.
                if (result.Pods.Any(p => !streamed.Contains(p)))
                {
                    foreach (var pod in result.Pods.Where(p => !streamed.Contains(p)).ToList())
                    {
                        await StreamPodLogsAsync(client, ns, pod, containerName, output, context, cancellationToken);
                        streamed.Add(pod);
                    }
                }

                context.LogInformation($"Job {ns}/{name} completed");
                return;
            }

            await Task.Delay(poll, cancellationToken);
        }
    }

    private static async Task StreamPodLogsAsync(IKubernetes client, string ns, string pod, string container, OutputLogger output, IJobContext context, CancellationToken cancellationToken)
    {
        try
        {
            using var stream = await client.CoreV1.ReadNamespacedPodLogAsync(pod, ns, container: container, follow: true, cancellationToken: cancellationToken);

            var splitter = new LineSplitter(line => output.OnLine(line, false));
            var buffer = new byte[16 * 1024];
            int read;

            while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
                splitter.Append(buffer, 0, read);

            splitter.Flush();
        }
        catch (HttpOperationException ex) when (ex.Response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
        {
            // The pod was deleted, or its container never started.
            context.LogWarning($"Logs of pod {pod} are not available: {ex.Response.Content}");
        }
    }

    private static async Task<int?> ReadExitCodeAsync(IKubernetes client, string ns, string pod, string container, CancellationToken cancellationToken)
    {
        try
        {
            var status = await client.CoreV1.ReadNamespacedPodStatusAsync(pod, ns, cancellationToken: cancellationToken);
            var state = status.Status?.ContainerStatuses?.FirstOrDefault(s => s.Name == container)?.State;

            return state?.Terminated?.ExitCode;
        }
        catch (HttpOperationException ex) when (ex.Response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private static async Task DeleteJobAsync(IKubernetes client, string ns, string name, string configMapName, IJobContext context)
    {
        try
        {
            await client.BatchV1.DeleteNamespacedJobAsync(name, ns, propagationPolicy: "Background", cancellationToken: CancellationToken.None);
            context.LogInformation($"Job {ns}/{name} deleted");
        }
        catch (HttpOperationException ex) when (ex.Response.StatusCode == HttpStatusCode.NotFound)
        {
            // Already gone.
        }
        catch (Exception ex)
        {
            context.LogWarning($"Could not delete Job {ns}/{name}: {ex.Message}");
        }

        if (configMapName == null)
            return;

        try
        {
            await client.CoreV1.DeleteNamespacedConfigMapAsync(configMapName, ns, cancellationToken: CancellationToken.None);
        }
        catch (Exception)
        {
            // Owned by the Job, so garbage collection removes it anyway.
        }
    }
}
