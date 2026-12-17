using Fulow.Operator.Resources;

namespace Fulow.Operator.Reconciliation;

/// <summary>
/// Writes to the custom resources in the cluster.
/// </summary>
public interface IResourceStore
{
    /// <summary>Adds the finalizer. Updates <see cref="FulowResource.ResourceVersion"/>.</summary>
    Task AddFinalizerAsync(FulowResource resource, CancellationToken cancellationToken);

    /// <summary>Removes the finalizer, which lets Kubernetes delete the resource.</summary>
    Task RemoveFinalizerAsync(FulowResource resource, CancellationToken cancellationToken);

    /// <summary>Replaces the status.</summary>
    Task WriteStatusAsync(FulowResource resource, ResourceStatus status, CancellationToken cancellationToken);
}

/// <summary>
/// What an apply did.
/// </summary>
/// <param name="Message">Short summary, e.g. "created job nightly-report".</param>
/// <param name="FulowId">Id of the item, when known.</param>
public sealed record ApplyResult(string Message, string FulowId = null);

/// <summary>
/// Makes Fulow match a resource.
/// </summary>
public interface IFulowApplier
{
    /// <summary>
    /// The text that is applied: the hash of it decides whether the resource changed. Throws
    /// <see cref="ApplyException"/> when the spec cannot be turned into a document.
    /// </summary>
    string Render(FulowResource resource);

    /// <summary>Creates or updates the item. Throws <see cref="ApplyException"/> on failure.</summary>
    Task<ApplyResult> ApplyAsync(FulowResource resource, CancellationToken cancellationToken);

    /// <summary>Deletes what the resource created; nothing when it is already gone. Throws <see cref="ApplyException"/> on failure.</summary>
    Task DeleteAsync(FulowResource resource, CancellationToken cancellationToken);
}

/// <summary>
/// Picks the applier for a kind.
/// </summary>
public interface IApplierRouter
{
    /// <summary>The applier of the resource's kind.</summary>
    IFulowApplier For(ResourceKind kind);
}

/// <summary>
/// An apply or delete that failed, with a message fit for the resource's status.
/// </summary>
public sealed class ApplyException(string message, Exception inner = null) : Exception(message, inner);
