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
/// Applies manifests with server-side apply, like <c>kubectl apply --server-side</c>. Every document is checked against
/// the worker's allowed kinds and namespaces before the first one is applied.
/// </summary>
public class KubectlApplyJob(IOptions<ContainerWorkerOptions> options, KubernetesClientFactory clientFactory) : IAsyncJobWithResult<KubectlApplyJobData, KubectlApplyResult>
{
    private readonly ContainerWorkerOptions _options = options.Value;

    public async Task<KubectlApplyResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<KubectlApplyJobData>() ?? throw new PermanentJobException("KubectlApplyJobData is required but was null");
        var k8sOptions = _options.Kubernetes;

        if (!k8sOptions.AllowApply)
            throw new PermanentJobException("KubectlApplyJob is turned off on this worker (ContainerWorker:Kubernetes:AllowApply is false).");

        var plan = KubernetesManifests.PlanApply(data, k8sOptions);
        var client = clientFactory.Get();
        var result = new KubectlApplyResult { DryRun = data.DryRun };

        foreach (var (target, manifest) in plan)
        {
            var label = target.Namespaced ? $"{target.Kind} {target.Namespace}/{target.Name}" : $"{target.Kind} {target.Name}";
            var patch = new V1Patch(manifest.ToJsonString(), V1Patch.PatchType.ApplyPatch);

            try
            {
                if (target.Namespaced)
                {
                    await client.CustomObjects.PatchNamespacedCustomObjectAsync(patch, target.Group, target.Version, target.Namespace, target.Plural, target.Name,
                                                                                dryRun: data.DryRun ? "All" : null,
                                                                                fieldManager: k8sOptions.FieldManager,
                                                                                force: data.ForceConflicts,
                                                                                cancellationToken: context.CancellationToken);
                }
                else
                {
                    await client.CustomObjects.PatchClusterCustomObjectAsync(patch, target.Group, target.Version, target.Plural, target.Name,
                                                                             dryRun: data.DryRun ? "All" : null,
                                                                             fieldManager: k8sOptions.FieldManager,
                                                                             force: data.ForceConflicts,
                                                                             cancellationToken: context.CancellationToken);
                }
            }
            catch (HttpOperationException ex)
            {
                var message = $"Applying {label} failed ({(int)ex.Response.StatusCode}): {ex.Response.Content}";

                if (result.Applied.Count > 0)
                    message += $" Applied before it: {string.Join(", ", result.Applied.Select(a => $"{a.Kind} {a.Name}"))}.";

                // Bad manifests, conflicts and missing permissions do not go away on a retry; server errors may.
                if (ex.Response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.UnprocessableEntity or HttpStatusCode.UnsupportedMediaType)
                    throw new PermanentJobException(message);

                throw new ContainerFailedException(message);
            }

            context.LogInformation($"{(data.DryRun ? "Validated (dry run)" : "Applied")} {label}");

            result.Applied.Add(new AppliedObject
            {
                ApiVersion = target.ApiVersion,
                Kind = target.Kind,
                Name = target.Name,
                Namespace = target.Namespace,
            });
        }

        return result;
    }
}
