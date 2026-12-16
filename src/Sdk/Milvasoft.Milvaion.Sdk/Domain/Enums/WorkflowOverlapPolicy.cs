namespace Milvasoft.Milvaion.Sdk.Domain.Enums;

/// <summary>
/// What happens to a workflow run that is due while as many runs of the workflow as allowed are active.
/// </summary>
public enum WorkflowOverlapPolicy
{
    /// <summary>
    /// Runs overlap freely.
    /// </summary>
    Allow,

    /// <summary>
    /// The run does not start.
    /// </summary>
    Skip,

    /// <summary>
    /// The run waits until another one has finished.
    /// </summary>
    Queue,

    /// <summary>
    /// Waiting runs of different concurrency keys take turns, so one key cannot starve the others.
    /// </summary>
    GroupRoundRobin,

    /// <summary>
    /// A new run cancels the oldest active runs of the same key until it fits.
    /// </summary>
    CancelInProgress,

    /// <summary>
    /// A new run that does not fit is cancelled; the active runs carry on.
    /// </summary>
    CancelNewest,
}
