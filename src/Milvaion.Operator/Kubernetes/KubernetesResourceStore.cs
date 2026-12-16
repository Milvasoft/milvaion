using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using k8s;
using k8s.Models;
using Milvaion.Operator.Reconciliation;
using Milvaion.Operator.Resources;

namespace Milvaion.Operator.Kubernetes;

/// <summary>
/// Writes finalizers and status with merge patches. The finalizer patches carry the resource version, so a patch made
/// from an old copy fails with a conflict instead of dropping another controller's finalizer.
/// </summary>
public sealed class KubernetesResourceStore(IKubernetes client) : IResourceStore
{
    // Nulls are written: in a merge patch null removes the field, which clears lastError after a success.
    private static readonly JsonSerializerOptions _statusJson = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    /// <inheritdoc/>
    public Task AddFinalizerAsync(MilvaionResource resource, CancellationToken cancellationToken)
        => PatchFinalizersAsync(resource, [.. resource.Finalizers.Append(ResourceKinds.Finalizer).Distinct()], cancellationToken);

    /// <inheritdoc/>
    public Task RemoveFinalizerAsync(MilvaionResource resource, CancellationToken cancellationToken)
        => PatchFinalizersAsync(resource, [.. resource.Finalizers.Where(f => f != ResourceKinds.Finalizer)], cancellationToken);

    /// <inheritdoc/>
    public async Task WriteStatusAsync(MilvaionResource resource, ResourceStatus status, CancellationToken cancellationToken)
    {
        var patch = new JsonObject { ["status"] = JsonSerializer.SerializeToNode(status, _statusJson) };

        var result = await client.CustomObjects.PatchNamespacedCustomObjectStatusAsync(new V1Patch(patch.ToJsonString(), V1Patch.PatchType.MergePatch),
                                                                                       ResourceKinds.Group, ResourceKinds.Version, resource.Namespace,
                                                                                       resource.Kind.Plural, resource.Name, cancellationToken: cancellationToken);

        resource.ResourceVersion = ResourceVersionOf(result) ?? resource.ResourceVersion;
    }

    private async Task PatchFinalizersAsync(MilvaionResource resource, List<string> finalizers, CancellationToken cancellationToken)
    {
        var patch = new JsonObject
        {
            ["metadata"] = new JsonObject
            {
                ["finalizers"] = new JsonArray([.. finalizers.Select(f => (JsonNode)f)]),
                ["resourceVersion"] = resource.ResourceVersion,
            },
        };

        var result = await client.CustomObjects.PatchNamespacedCustomObjectAsync(new V1Patch(patch.ToJsonString(), V1Patch.PatchType.MergePatch),
                                                                                 ResourceKinds.Group, ResourceKinds.Version, resource.Namespace,
                                                                                 resource.Kind.Plural, resource.Name, cancellationToken: cancellationToken);

        resource.ResourceVersion = ResourceVersionOf(result) ?? resource.ResourceVersion;
    }

    private static string ResourceVersionOf(object result)
        => result is JsonElement e && e.TryGetProperty("metadata", out var m) && m.TryGetProperty("resourceVersion", out var rv) ? rv.GetString() : null;
}
