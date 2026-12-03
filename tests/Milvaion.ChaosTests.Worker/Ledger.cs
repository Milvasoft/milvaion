using System.Globalization;
using System.Text;

namespace Milvaion.ChaosTests.Worker;

/// <summary>
/// Append-only record of job bodies, kept outside Milvaion so the suite can check what really ran. One file per process,
/// written through to disk on every line, so a killed process loses nothing it wrote.
/// </summary>
/// <remarks>
/// Line format: <c>S|occurrenceId|pid|utcTicks</c> when a body starts, <c>F|...</c> when it finishes.
/// </remarks>
public static class Ledger
{
    private static readonly Lock _lock = new();
    private static FileStream _stream;

    public static void Start(Guid occurrenceId) => Write('S', occurrenceId);

    public static void Finish(Guid occurrenceId) => Write('F', occurrenceId);

    private static void Write(char kind, Guid occurrenceId)
    {
        var directory = Environment.GetEnvironmentVariable("CHAOS_LEDGER_DIR");

        if (string.IsNullOrWhiteSpace(directory))
            return;

        var line = Encoding.UTF8.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{kind}|{occurrenceId}|{Environment.ProcessId}|{DateTime.UtcNow.Ticks}\n"));

        lock (_lock)
        {
            if (_stream == null)
            {
                Directory.CreateDirectory(directory);

                _stream = new FileStream(Path.Combine(directory, $"ledger-{Environment.ProcessId}-{Guid.NewGuid():N}.log"), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            }

            _stream.Write(line);
            _stream.Flush(flushToDisk: true);
        }
    }
}
