namespace Milvasoft.Milvaion.Sdk.Worker.Core;

/// <summary>
/// The attempt of the occurrence the current code works on, see <see cref="ScheduledJob.Attempt"/>. Follows the execution
/// context, so an attempt that is still running keeps its number when the next one starts.
/// </summary>
internal static class OccurrenceAttempt
{
    private static readonly AsyncLocal<int?> _current = new();

    /// <summary>
    /// Null when the dispatch carried none.
    /// </summary>
    public static int? Current
    {
        get => _current.Value;
        set => _current.Value = value;
    }
}
