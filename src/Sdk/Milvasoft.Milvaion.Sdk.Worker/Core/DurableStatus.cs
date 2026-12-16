namespace Milvasoft.Milvaion.Sdk.Worker.Core;

/// <summary>
/// The durable part of the status updates the current code publishes. Follows the execution context, like
/// <see cref="OccurrenceAttempt"/>, so the publishers and the local outbox see it without new parameters.
/// </summary>
internal static class DurableStatus
{
    private static readonly AsyncLocal<int?> _resume = new();
    private static readonly AsyncLocal<DurableReport> _report = new();

    /// <summary>
    /// The resume of the occurrence the current code works on, see <see cref="DurableJobState.Resume"/>. Null when the
    /// dispatch carried no durable state.
    /// </summary>
    public static int? Resume
    {
        get => _resume.Value;
        set => _resume.Value = value;
    }

    /// <summary>
    /// The report the next status update carries. Set around one publish with <see cref="With"/>.
    /// </summary>
    public static DurableReport Report => _report.Value;

    /// <summary>
    /// Puts <paramref name="report"/> into the status updates published until the result is disposed.
    /// </summary>
    public static IDisposable With(DurableReport report)
    {
        var previous = _report.Value;

        _report.Value = report;

        return new Restore(previous);
    }

    private sealed class Restore(DurableReport previous) : IDisposable
    {
        public void Dispose() => _report.Value = previous;
    }
}
