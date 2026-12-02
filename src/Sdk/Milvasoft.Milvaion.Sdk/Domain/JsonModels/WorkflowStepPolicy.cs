using System.Text.Json.Serialization;

namespace Milvasoft.Milvaion.Sdk.Domain.JsonModels;

/// <summary>
/// How a Task step is retried and how long it may run. With a policy the engine owns the retries; the worker's own retry is
/// off for the step.
/// </summary>
public class WorkflowStepPolicy
{
    /// <summary>
    /// Longest wait between two attempts, in seconds.
    /// </summary>
    public const int MaxWaitSeconds = 7 * 24 * 60 * 60;

    /// <summary>
    /// Number of attempts, the first one included.
    /// </summary>
    public int MaxAttempts { get; set; } = 1;

    /// <summary>
    /// How the wait between attempts grows.
    /// </summary>
    public WorkflowBackoff Backoff { get; set; }

    /// <summary>
    /// Wait before the second attempt, in seconds.
    /// </summary>
    public int BackoffSeconds { get; set; }

    /// <summary>
    /// Longest wait of an exponential backoff, in seconds.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MaxBackoffSeconds { get; set; }

    /// <summary>
    /// Time limit of one attempt, in seconds. Null uses the job's.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TimeoutSeconds { get; set; }

    /// <summary>
    /// Which failures are retried. A permanent job error never is.
    /// </summary>
    public WorkflowRetryOn RetryOn { get; set; }
}

/// <summary>
/// How the wait between attempts grows.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<WorkflowBackoff>))]
public enum WorkflowBackoff
{
    /// <summary>
    /// The same wait every time.
    /// </summary>
    [JsonStringEnumMemberName("fixed")]
    Fixed,

    /// <summary>
    /// Doubles every time.
    /// </summary>
    [JsonStringEnumMemberName("exponential")]
    Exponential,
}

/// <summary>
/// Which failures are retried.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<WorkflowRetryOn>))]
public enum WorkflowRetryOn
{
    /// <summary>
    /// Every failure.
    /// </summary>
    [JsonStringEnumMemberName("any")]
    Any,

    /// <summary>
    /// Timeouts, lost workers and failed dispatches.
    /// </summary>
    [JsonStringEnumMemberName("transient")]
    Transient,
}
