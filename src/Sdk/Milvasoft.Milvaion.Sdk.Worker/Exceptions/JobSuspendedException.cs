namespace Milvasoft.Milvaion.Sdk.Worker.Exceptions;

/// <summary>
/// Thrown by <c>SleepAsync</c> and <c>WaitForEventAsync</c> when the occurrence has to wait longer than a worker should hold
/// it. The worker reports the occurrence as Suspended and frees its slot; Milvaion sends it again when the timer is due or
/// the event arrives, and the job replays what it did so far.
/// </summary>
/// <remarks>
/// Do not catch it. A job that swallows it is still reported as Suspended when it returns, and any later durable call
/// throws it again.
/// </remarks>
public sealed class JobSuspendedException : Exception
{
    internal JobSuspendedException(DateTime until, string reason) : base(reason)
    {
        Until = until;
    }

    /// <summary>
    /// When the occurrence is sent again at the latest (UTC).
    /// </summary>
    public DateTime Until { get; }
}
