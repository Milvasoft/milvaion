namespace CloudJobsWorker.Services;

/// <summary>
/// Maps each provider's run states onto <see cref="RunPhase"/>. Plain strings, so they are testable without the SDKs.
/// </summary>
public static class RunStates
{
    /// <summary>
    /// AWS Glue job run state: SUCCEEDED; FAILED, ERROR, TIMEOUT, STOPPED, EXPIRED; otherwise (STARTING, RUNNING, STOPPING, WAITING) running.
    /// </summary>
    public static RunPhase Glue(string state) => Upper(state) switch
    {
        "SUCCEEDED" => RunPhase.Succeeded,
        "FAILED" or "ERROR" or "TIMEOUT" or "STOPPED" or "EXPIRED" => RunPhase.Failed,
        _ => RunPhase.Running
    };

    /// <summary>
    /// Amazon Athena query state: SUCCEEDED; FAILED, CANCELLED; otherwise (QUEUED, RUNNING) running.
    /// </summary>
    public static RunPhase Athena(string state) => Upper(state) switch
    {
        "SUCCEEDED" => RunPhase.Succeeded,
        "FAILED" or "CANCELLED" => RunPhase.Failed,
        _ => RunPhase.Running
    };

    /// <summary>
    /// Amazon ECS task: running until its last status is STOPPED; then succeeded only if it started and every container
    /// that reported an exit code exited with 0, and at least one did.
    /// </summary>
    /// <returns>The phase and, for failures, why.</returns>
    public static (RunPhase Phase, string Reason) Ecs(string lastStatus, string stopCode, string stoppedReason, IEnumerable<(string Name, int? ExitCode, string Reason)> containers)
    {
        if (Upper(lastStatus) != "STOPPED")
            return (RunPhase.Running, null);

        var list = containers?.ToList() ?? [];

        if (Upper(stopCode) is "TASKFAILEDTOSTART")
            return (RunPhase.Failed, $"task failed to start: {stoppedReason}");

        var failed = list.Where(c => c.ExitCode is not null && c.ExitCode != 0).ToList();

        if (failed.Count > 0)
            return (RunPhase.Failed, string.Join("; ", failed.Select(c => $"container {c.Name} exited with {c.ExitCode}{(string.IsNullOrWhiteSpace(c.Reason) ? "" : $" ({c.Reason})")}")));

        if (!list.Any(c => c.ExitCode is not null))
            return (RunPhase.Failed, $"no container reported an exit code: {stoppedReason ?? stopCode ?? "unknown reason"}");

        return (RunPhase.Succeeded, null);
    }

    /// <summary>
    /// Databricks run state: terminal when the life cycle state is TERMINATED, SKIPPED or INTERNAL_ERROR, succeeded only with
    /// result state SUCCESS (or SUCCESS_WITH_FAILURES when <paramref name="allowSuccessWithFailures"/>).
    /// </summary>
    public static RunPhase Databricks(string lifeCycleState, string resultState, bool allowSuccessWithFailures = false)
    {
        var lifeCycle = Upper(lifeCycleState);

        if (lifeCycle is not ("TERMINATED" or "SKIPPED" or "INTERNAL_ERROR"))
            return RunPhase.Running;

        return Upper(resultState) switch
        {
            "SUCCESS" => RunPhase.Succeeded,
            "SUCCESS_WITH_FAILURES" when allowSuccessWithFailures => RunPhase.Succeeded,
            _ => RunPhase.Failed
        };
    }

    /// <summary>
    /// Azure Container Apps job execution status: Succeeded; Failed, Stopped, Degraded; otherwise (Running, Processing, Unknown) running.
    /// </summary>
    public static RunPhase ContainerApps(string status) => Upper(status) switch
    {
        "SUCCEEDED" => RunPhase.Succeeded,
        "FAILED" or "STOPPED" or "DEGRADED" => RunPhase.Failed,
        _ => RunPhase.Running
    };

    /// <summary>
    /// Google Cloud Run job execution: running until it has a completion time; then succeeded when no task failed or was cancelled
    /// and the "Completed" condition did not fail.
    /// </summary>
    public static RunPhase CloudRun(bool completed, int failedCount, int cancelledCount, string completedConditionState)
    {
        if (!completed)
            return RunPhase.Running;

        if (failedCount > 0 || cancelledCount > 0)
            return RunPhase.Failed;

        return Upper(completedConditionState) is "CONDITIONFAILED" or "CONDITION_FAILED" ? RunPhase.Failed : RunPhase.Succeeded;
    }

    private static string Upper(string value) => value?.Trim().ToUpperInvariant() ?? "";
}
