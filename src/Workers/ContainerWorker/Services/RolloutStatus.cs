namespace ContainerWorker.Services;

/// <summary>
/// Progress of a rollout, as <c>kubectl rollout status</c> reports it.
/// </summary>
/// <param name="Done">The rollout has finished.</param>
/// <param name="Failed">The rollout cannot finish (its progress deadline passed).</param>
/// <param name="Message">What is being waited for.</param>
public sealed record RolloutProgress(bool Done, bool Failed, string Message);

/// <summary>
/// Decides whether a rollout has finished, from the workload's status, with the same rules as <c>kubectl rollout status</c>.
/// </summary>
public static class RolloutStatus
{
    /// <summary>
    /// Status of a Deployment.
    /// </summary>
    public static RolloutProgress Deployment(long generation, long? observedGeneration, int? specReplicas, int? updatedReplicas, int? statusReplicas, int? availableReplicas, bool progressDeadlineExceeded)
    {
        if ((observedGeneration ?? 0) < generation)
            return new RolloutProgress(false, false, "Waiting for the deployment spec update to be observed");

        if (progressDeadlineExceeded)
            return new RolloutProgress(false, true, "The deployment exceeded its progress deadline");

        var desired = specReplicas ?? 1;
        var updated = updatedReplicas ?? 0;
        var total = statusReplicas ?? 0;
        var available = availableReplicas ?? 0;

        if (updated < desired)
            return new RolloutProgress(false, false, $"{updated} out of {desired} new replicas have been updated");

        if (total > updated)
            return new RolloutProgress(false, false, $"{total - updated} old replicas are pending termination");

        if (available < updated)
            return new RolloutProgress(false, false, $"{available} of {updated} updated replicas are available");

        return new RolloutProgress(true, false, "Successfully rolled out");
    }

    /// <summary>
    /// Status of a StatefulSet with the RollingUpdate strategy.
    /// </summary>
    public static RolloutProgress StatefulSet(long generation, long? observedGeneration, int? specReplicas, int? partition, int? readyReplicas, int? updatedReplicas, string currentRevision, string updateRevision)
    {
        if ((observedGeneration ?? 0) < generation)
            return new RolloutProgress(false, false, "Waiting for the statefulset spec update to be observed");

        var desired = specReplicas ?? 1;
        var ready = readyReplicas ?? 0;

        if (ready < desired)
            return new RolloutProgress(false, false, $"Waiting for {desired - ready} pods to be ready");

        if (partition is > 0)
        {
            var expected = desired - partition.Value;
            var updated = updatedReplicas ?? 0;

            if (updated < expected)
                return new RolloutProgress(false, false, $"Waiting for partitioned roll out to finish: {updated} out of {expected} new pods have been updated");

            return new RolloutProgress(true, false, $"Partitioned roll out complete: {updated} new pods have been updated");
        }

        if (!string.Equals(currentRevision, updateRevision, StringComparison.Ordinal))
            return new RolloutProgress(false, false, $"Waiting for the rolling update to complete: {updatedReplicas ?? 0} pods at revision {updateRevision}");

        return new RolloutProgress(true, false, $"Rolling update complete: {desired} pods at revision {currentRevision}");
    }

    /// <summary>
    /// Status of a DaemonSet with the RollingUpdate strategy.
    /// </summary>
    public static RolloutProgress DaemonSet(long generation, long? observedGeneration, int desiredNumberScheduled, int? updatedNumberScheduled, int? numberAvailable)
    {
        if ((observedGeneration ?? 0) < generation)
            return new RolloutProgress(false, false, "Waiting for the daemon set spec update to be observed");

        var updated = updatedNumberScheduled ?? 0;
        var available = numberAvailable ?? 0;

        if (updated < desiredNumberScheduled)
            return new RolloutProgress(false, false, $"{updated} out of {desiredNumberScheduled} new pods have been updated");

        if (available < desiredNumberScheduled)
            return new RolloutProgress(false, false, $"{available} of {desiredNumberScheduled} updated pods are available");

        return new RolloutProgress(true, false, "Successfully rolled out");
    }
}
