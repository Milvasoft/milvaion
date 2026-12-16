using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Milvaion.Operator.Resources;

namespace Milvaion.Operator.Reconciliation;

/// <summary>
/// Brings Milvaion in line with one resource.
/// </summary>
/// <remarks>
/// <para>A live resource gets the finalizer, then its spec is applied when it changed since the last success, when the
/// last attempt failed and its back-off has passed, or when the re-apply interval has passed (which undoes edits made
/// in the dashboard). The status records the generation and spec hash that are applied, and the last error.</para>
/// <para>A resource being deleted has its item deleted in Milvaion (unless its deletion policy is orphan), then the
/// finalizer is removed. A failed delete keeps the finalizer and is retried.</para>
/// <para>Status writes cause watch events. They come back here and find nothing to do, because the hash and times in
/// the status say the resource is up to date or waiting for its back-off.</para>
/// </remarks>
public sealed class Reconciler(IResourceStore store, IApplierRouter appliers, TimeProvider clock, TimeSpan reapplyInterval, ILogger<Reconciler> logger)
{
    /// <summary>Ready.</summary>
    public const string Ready = "Ready";

    /// <summary>Failed.</summary>
    public const string Failed = "Failed";

    /// <summary>Deleting.</summary>
    public const string Deleting = "Deleting";

    /// <summary>Longest wait between two failed attempts.</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    private const int MaxErrorLength = 1024;

    /// <summary>
    /// Wait after <paramref name="failures"/> failed attempts in a row: 10 s, doubled each time, at most five minutes.
    /// </summary>
    public static TimeSpan Backoff(int failures)
    {
        if (failures <= 0)
            return TimeSpan.Zero;

        var seconds = 10 * Math.Pow(2, Math.Min(failures - 1, 10));

        return TimeSpan.FromSeconds(Math.Min(seconds, MaxBackoff.TotalSeconds));
    }

    /// <summary>
    /// Reconciles the resource. Returns what was done, for logs and tests.
    /// </summary>
    public async Task<ReconcileOutcome> ReconcileAsync(MilvaionResource resource, CancellationToken cancellationToken)
    {
        var applier = appliers.For(resource.Kind);

        if (resource.Deleting)
            return await DeleteAsync(resource, applier, cancellationToken);

        if (!resource.Finalizers.Contains(ResourceKinds.Finalizer))
        {
            await store.AddFinalizerAsync(resource, cancellationToken);
            resource.Finalizers.Add(ResourceKinds.Finalizer);
        }

        var now = clock.GetUtcNow();
        var status = resource.Status ?? new ResourceStatus();

        string hash;

        try
        {
            hash = Hash(applier.Render(resource));
        }
        catch (ApplyException ex)
        {
            // An invalid spec does not get better by retrying; it waits for the next edit.
            if (status.Phase == Failed && status.ObservedGeneration == resource.Generation && status.LastError == Truncate(ex.Message))
                return ReconcileOutcome.UpToDate;

            await WriteStatusAsync(resource, status with
            {
                Phase = Failed,
                ObservedGeneration = resource.Generation,
                SpecHash = null,
                LastAttemptTime = now,
                Failures = status.Failures + 1,
                LastError = Truncate(ex.Message),
            }, cancellationToken);

            return ReconcileOutcome.Invalid;
        }

        if (hash == status.AppliedSpecHash && status.Phase == Ready && status.LastAppliedTime is { } applied && now - applied < reapplyInterval)
            return ReconcileOutcome.UpToDate;

        if (hash == status.SpecHash && status.Phase == Failed && status.LastAttemptTime is { } tried && now - tried < Backoff(status.Failures))
            return ReconcileOutcome.Waiting;

        try
        {
            var result = await applier.ApplyAsync(resource, cancellationToken);

            await WriteStatusAsync(resource, status with
            {
                Phase = Ready,
                ObservedGeneration = resource.Generation,
                AppliedGeneration = resource.Generation,
                SpecHash = hash,
                AppliedSpecHash = hash,
                LastAppliedTime = now,
                LastAttemptTime = now,
                Failures = 0,
                LastError = null,
                Message = result.Message,
                MilvaionName = resource.MilvaionName,
                MilvaionId = result.MilvaionId ?? status.MilvaionId,
            }, cancellationToken);

            logger.LogInformation("Applied {Kind} {Key}: {Message}", resource.Kind.Kind, resource.Key, result.Message);

            return ReconcileOutcome.Applied;
        }
        catch (ApplyException ex)
        {
            var failures = hash == status.SpecHash ? status.Failures + 1 : 1;

            await WriteStatusAsync(resource, status with
            {
                Phase = Failed,
                ObservedGeneration = resource.Generation,
                SpecHash = hash,
                LastAttemptTime = now,
                Failures = failures,
                LastError = Truncate(ex.Message),
            }, cancellationToken);

            logger.LogWarning("Applying {Kind} {Key} failed (attempt {Failures}, next in {Backoff}): {Error}", resource.Kind.Kind, resource.Key, failures, Backoff(failures), ex.Message);

            return ReconcileOutcome.Failed;
        }
    }

    private async Task<ReconcileOutcome> DeleteAsync(MilvaionResource resource, IMilvaionApplier applier, CancellationToken cancellationToken)
    {
        if (!resource.Finalizers.Contains(ResourceKinds.Finalizer))
            return ReconcileOutcome.UpToDate;

        var status = resource.Status ?? new ResourceStatus();
        var now = clock.GetUtcNow();

        if (!resource.Orphans)
        {
            if (status.Phase == Deleting && status.LastAttemptTime is { } tried && now - tried < Backoff(status.Failures))
                return ReconcileOutcome.Waiting;

            try
            {
                await applier.DeleteAsync(resource, cancellationToken);
            }
            catch (ApplyException ex)
            {
                await WriteStatusAsync(resource, status with
                {
                    Phase = Deleting,
                    LastAttemptTime = now,
                    Failures = status.Phase == Deleting ? status.Failures + 1 : 1,
                    LastError = Truncate(ex.Message),
                }, cancellationToken);

                logger.LogWarning("Deleting {Kind} {Key} from Milvaion failed: {Error}", resource.Kind.Kind, resource.Key, ex.Message);

                return ReconcileOutcome.Failed;
            }
        }

        await store.RemoveFinalizerAsync(resource, cancellationToken);
        resource.Finalizers.Remove(ResourceKinds.Finalizer);

        logger.LogInformation("{Action} {Kind} {Key}", resource.Orphans ? "Released" : "Deleted", resource.Kind.Kind, resource.Key);

        return ReconcileOutcome.Deleted;
    }

    private async Task WriteStatusAsync(MilvaionResource resource, ResourceStatus status, CancellationToken cancellationToken)
    {
        await store.WriteStatusAsync(resource, status, cancellationToken);
        resource.Status = status;
    }

    /// <summary>SHA-256 of the text, as lower-case hex.</summary>
    public static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text ?? string.Empty)));

    private static string Truncate(string message)
    {
        message = message?.Trim() ?? "unknown error";

        return message.Length <= MaxErrorLength ? message : message[..MaxErrorLength] + "...";
    }
}

/// <summary>
/// What a reconcile did.
/// </summary>
public enum ReconcileOutcome
{
    /// <summary>Nothing to do.</summary>
    UpToDate,

    /// <summary>Applied the spec.</summary>
    Applied,

    /// <summary>The apply failed; it is retried after the back-off.</summary>
    Failed,

    /// <summary>The last attempt failed and its back-off has not passed.</summary>
    Waiting,

    /// <summary>The spec cannot be applied as written; waits for an edit.</summary>
    Invalid,

    /// <summary>Deleted (or released) and the finalizer removed.</summary>
    Deleted,
}
