using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Milvaion.Operator.Resources;

/// <summary>
/// Status the operator writes on a resource.
/// </summary>
public sealed record ResourceStatus
{
    /// <summary>Ready (applied), Failed (the last attempt failed) or Deleting.</summary>
    public string Phase { get; init; }

    /// <summary>metadata.generation the last attempt was made for.</summary>
    public long? ObservedGeneration { get; init; }

    /// <summary>metadata.generation that is applied in Milvaion: the applied version of the spec.</summary>
    public long? AppliedGeneration { get; init; }

    /// <summary>Hash of the document the last attempt sent.</summary>
    public string SpecHash { get; init; }

    /// <summary>Hash of the document that is applied in Milvaion.</summary>
    public string AppliedSpecHash { get; init; }

    /// <summary>When the spec was last applied successfully.</summary>
    public DateTimeOffset? LastAppliedTime { get; init; }

    /// <summary>When the last attempt was made.</summary>
    public DateTimeOffset? LastAttemptTime { get; init; }

    /// <summary>Failed attempts in a row; sets the wait before the next one.</summary>
    public int Failures { get; init; }

    /// <summary>Error of the last attempt; null after a success.</summary>
    public string LastError { get; init; }

    /// <summary>What the last successful apply did.</summary>
    public string Message { get; init; }

    /// <summary>Name of the item in Milvaion.</summary>
    public string MilvaionName { get; init; }

    /// <summary>Id of the item in Milvaion, when known (calendars).</summary>
    public string MilvaionId { get; init; }
}

/// <summary>
/// A custom resource as the operator sees it: identity, spec and status.
/// </summary>
public sealed class MilvaionResource
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Its kind.</summary>
    public ResourceKind Kind { get; init; }

    /// <summary>Namespace.</summary>
    public string Namespace { get; init; }

    /// <summary>Name.</summary>
    public string Name { get; init; }

    /// <summary>metadata.uid.</summary>
    public string Uid { get; init; }

    /// <summary>metadata.resourceVersion.</summary>
    public string ResourceVersion { get; set; }

    /// <summary>metadata.generation.</summary>
    public long Generation { get; init; }

    /// <summary>Whether metadata.deletionTimestamp is set.</summary>
    public bool Deleting { get; init; }

    /// <summary>metadata.finalizers.</summary>
    public List<string> Finalizers { get; init; } = [];

    /// <summary>metadata.annotations.</summary>
    public Dictionary<string, string> Annotations { get; init; } = [];

    /// <summary>spec.</summary>
    public JsonObject Spec { get; init; } = [];

    /// <summary>status; null before the first reconcile.</summary>
    public ResourceStatus Status { get; set; }

    /// <summary><c>namespace/name</c>.</summary>
    public string Key => $"{Namespace}/{Name}";

    /// <summary>Name of the item in Milvaion: the name annotation, or the resource name.</summary>
    public string MilvaionName => Annotations.TryGetValue(ResourceKinds.NameAnnotation, out var n) && !string.IsNullOrWhiteSpace(n) ? n.Trim() : Name;

    /// <summary>
    /// The tag that marks the jobs and workflows of this resource in Milvaion. One tag per resource, so pruning with
    /// it removes only what this resource created.
    /// </summary>
    public string ManagedTag => $"k8s:{Namespace}/{Name}";

    /// <summary>Whether the annotation is "true".</summary>
    public bool Flag(string annotation) => Annotations.TryGetValue(annotation, out var v) && string.Equals(v?.Trim(), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether deleting the resource leaves the item in Milvaion.</summary>
    public bool Orphans => Annotations.TryGetValue(ResourceKinds.DeletionPolicyAnnotation, out var v) && string.Equals(v?.Trim(), "orphan", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Reads a resource from its JSON. Returns null when the kind is not one of ours.
    /// </summary>
    public static MilvaionResource FromJson(JsonElement element)
    {
        var node = JsonNode.Parse(element.GetRawText()) as JsonObject;

        return node is null ? null : FromJson(node);
    }

    /// <summary>
    /// Reads a resource from its JSON. Returns null when the kind is not one of ours.
    /// </summary>
    public static MilvaionResource FromJson(JsonObject node)
    {
        var kind = ResourceKinds.Find(node["kind"]?.GetValue<string>());

        if (kind is null)
            return null;

        var metadata = node["metadata"] as JsonObject ?? [];

        return new MilvaionResource
        {
            Kind = kind,
            Namespace = metadata["namespace"]?.GetValue<string>(),
            Name = metadata["name"]?.GetValue<string>(),
            Uid = metadata["uid"]?.GetValue<string>(),
            ResourceVersion = metadata["resourceVersion"]?.GetValue<string>(),
            Generation = metadata["generation"]?.GetValue<long>() ?? 0,
            Deleting = metadata["deletionTimestamp"] is not null,
            Finalizers = metadata["finalizers"] is JsonArray f ? [.. f.Select(x => x?.GetValue<string>()).Where(x => x is not null)] : [],
            Annotations = metadata["annotations"] is JsonObject a ? a.ToDictionary(p => p.Key, p => p.Value?.GetValue<string>()) : [],
            Spec = node["spec"]?.DeepClone() as JsonObject ?? [],
            Status = node["status"] is JsonObject s ? s.Deserialize<ResourceStatus>(Json) : null,
        };
    }
}
