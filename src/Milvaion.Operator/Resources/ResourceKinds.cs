namespace Milvaion.Operator.Resources;

/// <summary>
/// One kind of custom resource the operator reconciles.
/// </summary>
/// <param name="Kind">Kubernetes kind, e.g. MilvaionJob.</param>
/// <param name="Plural">Plural resource name, e.g. milvaionjobs.</param>
/// <param name="DocumentKind">Kind of the <c>milvaion/v1</c> document the spec becomes, e.g. Job.</param>
public sealed record ResourceKind(string Kind, string Plural, string DocumentKind);

/// <summary>
/// The custom resources of the <c>milvaion.com</c> API group.
/// </summary>
public static class ResourceKinds
{
    /// <summary>API group.</summary>
    public const string Group = "milvaion.com";

    /// <summary>API version served.</summary>
    public const string Version = "v1alpha1";

    /// <summary>Finalizer that keeps a resource until its Milvaion item is deleted.</summary>
    public const string Finalizer = "milvaion.com/cleanup";

    /// <summary>Annotation: name of the item in Milvaion, when it differs from the resource name.</summary>
    public const string NameAnnotation = "milvaion.com/name";

    /// <summary>Annotation: "orphan" leaves the item in Milvaion when the resource is deleted.</summary>
    public const string DeletionPolicyAnnotation = "milvaion.com/deletion-policy";

    /// <summary>Annotation: "true" lets the operator delete and re-create a job whose worker changed (drops its run history).</summary>
    public const string AllowReplaceAnnotation = "milvaion.com/allow-replace";

    /// <summary>Annotation: "true" overwrites a workflow that was edited in the dashboard or has an unpublished draft.</summary>
    public const string ForceAnnotation = "milvaion.com/force";

    /// <summary>A scheduled job.</summary>
    public static ResourceKind Job { get; } = new("MilvaionJob", "milvaionjobs", "Job");

    /// <summary>A workflow.</summary>
    public static ResourceKind Workflow { get; } = new("MilvaionWorkflow", "milvaionworkflows", "Workflow");

    /// <summary>An exclusion calendar.</summary>
    public static ResourceKind Calendar { get; } = new("MilvaionCalendar", "milvaioncalendars", "Calendar");

    /// <summary>All of them, in the order they are watched.</summary>
    public static IReadOnlyList<ResourceKind> All { get; } = [Calendar, Job, Workflow];

    /// <summary>The kind with this Kubernetes kind name; null when unknown.</summary>
    public static ResourceKind Find(string kind) => All.FirstOrDefault(k => k.Kind == kind);
}
