using System.Text.RegularExpressions;

namespace Milvaion.Application.Workflows;

/// <summary>
/// Whether and when a failed step is run again.
/// </summary>
public static partial class WorkflowStepRetry
{
    /// <summary>
    /// Error of a step that could not be handed to the message broker.
    /// </summary>
    public const string PublishFailedError = "Failed to publish to the message broker";

    /// <summary>
    /// First wait of a step retried by the workflow's MaxStepRetries, in seconds.
    /// </summary>
    public const int DefaultBackoffSeconds = 10;

    /// <summary>
    /// Longest wait of a step retried by the workflow's MaxStepRetries, in seconds.
    /// </summary>
    public const int DefaultMaxBackoffSeconds = 300;

    // The .NET worker marks permanent failures with the prefix. Other SDKs report the type of the exception.
    [GeneratedRegex(@"\A(\[PERMANENT FAILURE\]|Type: \S*Permanent(Job)?(Exception|Error)\s)")]
    private static partial Regex PermanentFailure();

    /// <summary>
    /// Whether the engine runs a failed step again.
    /// </summary>
    /// <param name="policy">The step's policy; null when it has none.</param>
    /// <param name="maxStepRetries">The workflow's retries, for steps without a policy.</param>
    /// <param name="retryCount">Retries made so far.</param>
    /// <param name="status">How the last attempt ended.</param>
    /// <param name="error">Why the last attempt failed.</param>
    public static bool ShouldRetry(WorkflowStepPolicy policy, int maxStepRetries, int retryCount, JobOccurrenceStatus status, string error)
    {
        if (error != null && PermanentFailure().IsMatch(error))
            return false;

        if (policy == null)
            return retryCount < maxStepRetries;

        return retryCount + 1 < policy.MaxAttempts && (policy.RetryOn == WorkflowRetryOn.Any || IsTransient(status, error));
    }

    /// <summary>
    /// How long to wait before the next attempt.
    /// </summary>
    public static TimeSpan GetBackoff(WorkflowStepPolicy policy, int retryCount)
    {
        // A step without a policy is retried by the workflow's MaxStepRetries. Running it again at once would hit the same
        // failure (a service still down, a lock still held), so it waits 10, 20, 40... seconds, at most five minutes.
        if (policy == null)
            return TimeSpan.FromSeconds(Math.Min(DefaultBackoffSeconds * Math.Pow(2, Math.Min(retryCount, 30)), DefaultMaxBackoffSeconds));

        if (policy.BackoffSeconds <= 0)
            return TimeSpan.Zero;

        var seconds = policy.Backoff == WorkflowBackoff.Exponential ? policy.BackoffSeconds * Math.Pow(2, Math.Min(retryCount, 30)) : policy.BackoffSeconds;

        return TimeSpan.FromSeconds(Math.Min(seconds, policy.MaxBackoffSeconds ?? WorkflowStepPolicy.MaxWaitSeconds));
    }

    // It timed out, its worker was lost, or it never reached a worker. An error of the job itself is not known to be transient.
    private static bool IsTransient(JobOccurrenceStatus status, string error)
        => status is JobOccurrenceStatus.TimedOut or JobOccurrenceStatus.Unknown || error == PublishFailedError;
}
