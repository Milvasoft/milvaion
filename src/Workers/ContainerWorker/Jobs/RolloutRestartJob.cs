using ContainerWorker.Options;
using ContainerWorker.Services;
using k8s;
using k8s.Autorest;
using k8s.Models;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Net;

namespace ContainerWorker.Jobs;

/// <summary>
/// Restarts the pods of a Deployment, StatefulSet or DaemonSet, like <c>kubectl rollout restart</c>, and optionally
/// waits for the rollout like <c>kubectl rollout status</c>.
/// </summary>
public class RolloutRestartJob(IOptions<ContainerWorkerOptions> options, KubernetesClientFactory clientFactory) : IAsyncJobWithResult<RolloutRestartJobData, RolloutRestartResult>
{
    private readonly ContainerWorkerOptions _options = options.Value;

    public async Task<RolloutRestartResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<RolloutRestartJobData>() ?? throw new PermanentJobException("RolloutRestartJobData is required but was null");
        var k8sOptions = _options.Kubernetes;

        if (!k8sOptions.AllowRolloutRestart)
            throw new PermanentJobException("RolloutRestartJob is turned off on this worker (ContainerWorker:Kubernetes:AllowRolloutRestart is false).");

        if (!Enum.IsDefined(data.Kind))
            throw new PermanentJobException($"Kind '{data.Kind}' is not Deployment, StatefulSet or DaemonSet.");

        var name = data.Name?.Trim();

        if (!KubernetesManifests.IsValidName(name))
            throw new PermanentJobException($"Name '{data.Name}' is not a valid workload name.");

        if (data.TimeoutSeconds < 0)
            throw new PermanentJobException("TimeoutSeconds cannot be negative.");

        var ns = KubernetesManifests.ResolveNamespace(data.Namespace, k8sOptions);
        var client = clientFactory.Get();
        var restartedAt = DateTimeOffset.UtcNow;
        var patch = new V1Patch(KubernetesManifests.BuildRestartPatch(restartedAt), V1Patch.PatchType.StrategicMergePatch);
        var cancellationToken = context.CancellationToken;

        try
        {
            switch (data.Kind)
            {
                case RolloutKind.Deployment:
                    await client.AppsV1.PatchNamespacedDeploymentAsync(patch, name, ns, fieldManager: k8sOptions.FieldManager, cancellationToken: cancellationToken);
                    break;
                case RolloutKind.StatefulSet:
                    await client.AppsV1.PatchNamespacedStatefulSetAsync(patch, name, ns, fieldManager: k8sOptions.FieldManager, cancellationToken: cancellationToken);
                    break;
                case RolloutKind.DaemonSet:
                    await client.AppsV1.PatchNamespacedDaemonSetAsync(patch, name, ns, fieldManager: k8sOptions.FieldManager, cancellationToken: cancellationToken);
                    break;
            }
        }
        catch (HttpOperationException ex) when (ex.Response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden or HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
        {
            throw new PermanentJobException($"{data.Kind} {ns}/{name} could not be restarted ({(int)ex.Response.StatusCode}): {ex.Response.Content}");
        }

        context.LogInformation($"{data.Kind} {ns}/{name} restarted");

        var result = new RolloutRestartResult
        {
            Kind = data.Kind.ToString(),
            Name = name,
            Namespace = ns,
            RestartedAt = restartedAt.UtcDateTime.ToString("O"),
            Status = "Restart requested",
        };

        if (!data.Wait)
            return result;

        using var timeout = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);

        if (data.TimeoutSeconds > 0)
            timeout.CancelAfter(TimeSpan.FromSeconds(data.TimeoutSeconds));

        var poll = TimeSpan.FromSeconds(Math.Max(1, k8sOptions.PollIntervalSeconds));
        string lastMessage = null;

        try
        {
            while (true)
            {
                var progress = await ReadProgressAsync(client, data.Kind, name, ns, linked.Token);

                if (progress.Message != lastMessage)
                {
                    context.LogInformation(progress.Message);
                    lastMessage = progress.Message;
                }

                result.Status = progress.Message;

                if (progress.Failed)
                    throw new ContainerFailedException($"{data.Kind} {ns}/{name} rollout failed: {progress.Message}");

                if (progress.Done)
                {
                    result.Completed = true;
                    return result;
                }

                await Task.Delay(poll, linked.Token);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"{data.Kind} {ns}/{name} did not finish rolling out within {data.TimeoutSeconds} seconds. Last status: {lastMessage}");
        }
    }

    private static async Task<RolloutProgress> ReadProgressAsync(IKubernetes client, RolloutKind kind, string name, string ns, CancellationToken cancellationToken)
    {
        switch (kind)
        {
            case RolloutKind.Deployment:
            {
                var d = await client.AppsV1.ReadNamespacedDeploymentStatusAsync(name, ns, cancellationToken: cancellationToken);
                var deadlineExceeded = d.Status?.Conditions?.Any(c => c.Type == "Progressing" && c.Reason == "ProgressDeadlineExceeded") == true;

                return RolloutStatus.Deployment(d.Metadata.Generation ?? 0, d.Status?.ObservedGeneration, d.Spec?.Replicas, d.Status?.UpdatedReplicas, d.Status?.Replicas, d.Status?.AvailableReplicas, deadlineExceeded);
            }
            case RolloutKind.StatefulSet:
            {
                var s = await client.AppsV1.ReadNamespacedStatefulSetStatusAsync(name, ns, cancellationToken: cancellationToken);

                if (s.Spec?.UpdateStrategy?.Type == "OnDelete")
                    return new RolloutProgress(true, false, "The StatefulSet uses the OnDelete strategy; pods restart when they are deleted");

                return RolloutStatus.StatefulSet(s.Metadata.Generation ?? 0, s.Status?.ObservedGeneration, s.Spec?.Replicas, s.Spec?.UpdateStrategy?.RollingUpdate?.Partition, s.Status?.ReadyReplicas, s.Status?.UpdatedReplicas, s.Status?.CurrentRevision, s.Status?.UpdateRevision);
            }
            default:
            {
                var ds = await client.AppsV1.ReadNamespacedDaemonSetStatusAsync(name, ns, cancellationToken: cancellationToken);

                if (ds.Spec?.UpdateStrategy?.Type == "OnDelete")
                    return new RolloutProgress(true, false, "The DaemonSet uses the OnDelete strategy; pods restart when they are deleted");

                return RolloutStatus.DaemonSet(ds.Metadata.Generation ?? 0, ds.Status?.ObservedGeneration, ds.Status?.DesiredNumberScheduled ?? 0, ds.Status?.UpdatedNumberScheduled, ds.Status?.NumberAvailable);
            }
        }
    }
}
