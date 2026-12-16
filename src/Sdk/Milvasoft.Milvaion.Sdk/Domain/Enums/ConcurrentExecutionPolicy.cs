namespace Milvasoft.Milvaion.Sdk.Domain.Enums;

/// <summary>
/// Defines behavior when a job is triggered while a previous occurrence is still running.
/// </summary>
public enum ConcurrentExecutionPolicy
{
    /// <summary>
    /// Skip the new execution if the job is already running.
    /// New occurrence will NOT be created. A log message "Already running" will be recorded.
    /// This is the safest option for jobs that should not run concurrently.
    /// </summary>
    Skip = 0,

    /// <summary>
    /// Queue the new execution to run after the current one completes.
    /// New occurrence will be created and wait in queue.
    /// Use for jobs where every execution is important and order matters.
    /// </summary>
    Queue = 1,

    /// <summary>
    /// Runs wait like <see cref="Queue"/>, but waiting runs of different concurrency keys take turns: one run of each key
    /// is released before a second run of any key. Use with <see cref="ScheduledJob.ConcurrencyKey"/> so that one busy
    /// customer cannot starve the others.
    /// </summary>
    GroupRoundRobin = 2,

    /// <summary>
    /// A new run cancels the oldest active runs of the same key (or of the job, without a key) until it fits, then starts.
    /// Use when only the latest input matters, for example a re-index of the same document.
    /// </summary>
    CancelInProgress = 3,

    /// <summary>
    /// A new run that does not fit is cancelled; the active runs carry on. Unlike <see cref="Skip"/> the occurrence is
    /// recorded as Cancelled with the reason, so it shows in the history.
    /// </summary>
    CancelNewest = 4
}
