using Milvaion.Operator.Resources;

namespace Milvaion.Operator.Reconciliation;

/// <summary>
/// Writes to the custom resources in the cluster.
/// </summary>
public interface IResourceStore
{
    /// <summary>Adds the finalizer. Updates <see cref="MilvaionResource.ResourceVersion"/>.</summary>
    Task AddFinalizerAsync(MilvaionResource resource, CancellationToken cancellationToken);

    /// <summary>Removes the finalizer, which lets Kubernetes delete the resource.</summary>
    Task RemoveFinalizerAsync(MilvaionResource resource, CancellationToken cancellationToken);

    /// <summary>Replaces the status.</summary>
    Task WriteStatusAsync(MilvaionResource resource, ResourceStatus status, CancellationToken cancellationToken);
}

/// <summary>
/// What an apply did.
/// </summary>
/// <param name="Message">Short summary, e.g. "created job nightly-report".</param>
/// <param name="MilvaionId">Id of the item, when known.</param>
public sealed record ApplyResult(string Message, string MilvaionId = null);

/// <summary>
/// Makes Milvaion match a resource.
/// </summary>
public interface IMilvaionApplier
{
    /// <summary>
    /// The text that is applied: the hash of it decides whether the resource changed. Throws
    /// <see cref="ApplyException"/> when the spec cannot be turned into a document.
    /// </summary>
    string Render(MilvaionResource resource);

    /// <summary>Creates or updates the item. Throws <see cref="ApplyException"/> on failure.</summary>
    Task<ApplyResult> ApplyAsync(MilvaionResource resource, CancellationToken cancellationToken);

    /// <summary>Deletes what the resource created; nothing when it is already gone. Throws <see cref="ApplyException"/> on failure.</summary>
    Task DeleteAsync(MilvaionResource resource, CancellationToken cancellationToken);
}

/// <summary>
/// Picks the applier for a kind.
/// </summary>
public interface IApplierRouter
{
    /// <summary>The applier of the resource's kind.</summary>
    IMilvaionApplier For(ResourceKind kind);
}

/// <summary>
/// An apply or delete that failed, with a message fit for the resource's status.
/// </summary>
public sealed class ApplyException(string message, Exception inner = null) : Exception(message, inner);
