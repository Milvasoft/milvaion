using System.Globalization;

namespace Milvaion.ChaosTests.Infrastructure;

/// <summary>
/// One line of the chaos jobs' ledger.
/// </summary>
public sealed record LedgerEntry(char Kind, Guid OccurrenceId, int ProcessId, DateTime At)
{
    public bool IsStart => Kind == 'S';

    public bool IsFinish => Kind == 'F';
}

/// <summary>
/// What a job body really did, independently of what Milvaion reports.
/// </summary>
public sealed class LedgerReader(string directory)
{
    public List<LedgerEntry> ReadAll()
    {
        var entries = new List<LedgerEntry>();

        if (!Directory.Exists(directory))
            return entries;

        foreach (var file in Directory.GetFiles(directory, "ledger-*.log"))
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);

            while (reader.ReadLine() is { } line)
            {
                var parts = line.Split('|');

                // A killed process can leave half a line behind.
                if (parts.Length != 4 || !Guid.TryParse(parts[1], out var id) || !long.TryParse(parts[3], CultureInfo.InvariantCulture, out var ticks))
                    continue;

                entries.Add(new LedgerEntry(parts[0][0], id, int.Parse(parts[2], CultureInfo.InvariantCulture), new DateTime(ticks, DateTimeKind.Utc)));
            }
        }

        return [.. entries.OrderBy(e => e.At)];
    }

    public List<LedgerEntry> Of(Guid occurrenceId) => [.. ReadAll().Where(e => e.OccurrenceId == occurrenceId)];

    public int Starts(Guid occurrenceId) => Of(occurrenceId).Count(e => e.IsStart);

    public int Finishes(Guid occurrenceId) => Of(occurrenceId).Count(e => e.IsFinish);

    /// <summary>
    /// Occurrences whose body ran more than once at the same time. An attempt is the span from its start to its finish in
    /// the same process, or to the end of that process's entries when it was killed.
    /// </summary>
    public static List<Guid> ConcurrentExecutions(IEnumerable<LedgerEntry> entries, IReadOnlyDictionary<int, DateTime> processEnds = null)
    {
        var result = new List<Guid>();

        foreach (var group in entries.GroupBy(e => e.OccurrenceId))
        {
            var spans = new List<(DateTime From, DateTime To)>();

            foreach (var start in group.Where(e => e.IsStart))
            {
                var finish = group.Where(e => e.IsFinish && e.ProcessId == start.ProcessId && e.At >= start.At).Select(e => (DateTime?)e.At).FirstOrDefault();
                var end = finish ?? (processEnds != null && processEnds.TryGetValue(start.ProcessId, out var killed) ? killed : DateTime.MaxValue);

                spans.Add((start.At, end));
            }

            var ordered = spans.OrderBy(s => s.From).ToList();

            for (var i = 1; i < ordered.Count; i++)
            {
                if (ordered[i].From < ordered[i - 1].To)
                {
                    result.Add(group.Key);
                    break;
                }
            }
        }

        return result;
    }
}
