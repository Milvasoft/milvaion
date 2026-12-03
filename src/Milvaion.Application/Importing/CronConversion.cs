using System.Globalization;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Importing;

/// <summary>
/// The result of converting a schedule: a six part Milvaion cron (seconds first), the time zone the source named, and
/// notes. <see cref="Cron"/> is null when the schedule cannot be expressed.
/// </summary>
public sealed record CronResult(string Cron, string TimeZoneId, List<ImportNote> Notes)
{
    /// <summary>Whether a cron came out.</summary>
    public bool Ok => Cron != null;

    /// <summary>Whether it came out but differs from the source in a way the user must check.</summary>
    public bool NeedsAttention => Notes.Any(n => n.Level != ImportNoteLevel.Info);

    internal static CronResult Fail(string message) => new(null, null, [new ImportNote(ImportNoteLevel.Unsupported, message)]);
}

/// <summary>
/// Converts the schedules of other tools to Milvaion's six part cron, which Cronos evaluates: seconds, minutes, hours,
/// day of month, month, day of week (0 or 7 = Sunday), with <c>L</c>, <c>W</c>, <c>#</c> and <c>?</c>.
/// </summary>
public static partial class CronConversion
{
    private static readonly Dictionary<string, string> _macros = new(StringComparer.OrdinalIgnoreCase)
    {
        ["@yearly"] = "0 0 0 1 1 *",
        ["@annually"] = "0 0 0 1 1 *",
        ["@monthly"] = "0 0 0 1 * *",
        ["@weekly"] = "0 0 0 * * 0",
        ["@daily"] = "0 0 0 * * *",
        ["@midnight"] = "0 0 0 * * *",
        ["@hourly"] = "0 0 * * * *",
    };

    /// <summary>
    /// Converts a Unix cron: five fields (crontab, Kubernetes), or six with seconds first and seven with a year when
    /// <paramref name="allowSeconds"/> is set (Hangfire, Temporal). Takes the macros, <c>@every</c> durations, and a
    /// <c>CRON_TZ=</c> or <c>TZ=</c> prefix.
    /// </summary>
    /// <param name="expression">The expression.</param>
    /// <param name="allowSeconds">Whether six and seven field forms are accepted.</param>
    /// <param name="vixieDays">Whether a day of month and a day of week given together mean either of them (Vixie cron, Kubernetes), which Milvaion cannot express.</param>
    public static CronResult FromUnix(string expression, bool allowSeconds = false, bool vixieDays = true)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return CronResult.Fail("The schedule is empty.");

        var notes = new List<ImportNote>();
        var text = Spaces().Replace(expression.Trim(), " ");
        string zone = null;

        var prefix = ZonePrefix().Match(text);

        if (prefix.Success)
        {
            zone = prefix.Groups["zone"].Value;
            text = text[prefix.Length..].Trim();
        }

        if (text.StartsWith('@'))
        {
            if (text.Equals("@reboot", StringComparison.OrdinalIgnoreCase))
                return CronResult.Fail("@reboot runs when the machine starts. Milvaion schedules by time only; run the command from the machine's start-up instead.");

            if (text.StartsWith("@every ", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryParseGoDuration(text[7..].Trim(), out var every))
                    return CronResult.Fail($"'{text}' has a duration that cannot be read.");

                var interval = FromInterval(every, TimeSpan.Zero);

                return interval with { TimeZoneId = zone };
            }

            if (!_macros.TryGetValue(text, out var macro))
                return CronResult.Fail($"'{text}' is not a cron macro Milvaion knows.");

            return Finish(macro, zone, notes);
        }

        var fields = text.Split(' ');

        switch (fields.Length)
        {
            case 5:
                fields = ["0", .. fields];
                break;
            case 6 when allowSeconds:
                break;
            case 7 when allowSeconds:
                if (!DropYear(fields[6], notes))
                    return new CronResult(null, zone, notes);

                fields = fields[..6];
                break;
            default:
                return CronResult.Fail($"'{expression}' has {fields.Length} fields; a cron has {(allowSeconds ? "five to seven" : "five")}.");
        }

        if (vixieDays && IsRestricted(fields[3]) && IsRestricted(fields[5]))
        {
            notes.Add(new ImportNote(ImportNoteLevel.Attention,
                $"'{expression}' gives a day of the month and a day of the week. Cron runs on days that match either; Milvaion runs only on days that match both. " +
                "Split it into two jobs, one per field, if both are meant."));
        }

        return Finish(string.Join(' ', fields), zone, notes);
    }

    /// <summary>
    /// Converts a Quartz cron: seconds, minutes, hours, day of month, month, day of week (1 = Sunday) and an optional
    /// year.
    /// </summary>
    public static CronResult FromQuartz(string expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
            return CronResult.Fail("The cron expression is empty.");

        var notes = new List<ImportNote>();
        var fields = Spaces().Replace(expression.Trim(), " ").Split(' ');

        if (fields.Length is < 6 or > 7)
            return CronResult.Fail($"'{expression}' has {fields.Length} fields; a Quartz cron has six or seven.");

        if (fields.Length == 7)
        {
            if (!DropYear(fields[6], notes))
                return new CronResult(null, null, notes);

            fields = fields[..6];
        }

        if (fields[3] != "?" && fields[5] != "?" && fields[3] != "*" && fields[5] != "*")
            return CronResult.Fail($"'{expression}' sets both a day of the month and a day of the week; Quartz requires '?' in one of them.");

        string dayOfWeek;

        try
        {
            dayOfWeek = QuartzDayOfWeek(fields[5]);
        }
        catch (FormatException ex)
        {
            return CronResult.Fail($"'{expression}': {ex.Message}");
        }

        fields[5] = dayOfWeek;

        return Finish(string.Join(' ', fields), null, notes);
    }

    /// <summary>
    /// Converts a fixed interval, with an offset from the start of the period, to a cron. Intervals that do not divide
    /// a minute, an hour or a day evenly cannot be expressed exactly and come out approximated, with a note.
    /// </summary>
    public static CronResult FromInterval(TimeSpan interval, TimeSpan offset)
    {
        if (interval <= TimeSpan.Zero)
            return CronResult.Fail("The interval must be longer than zero.");

        if (interval.Ticks % TimeSpan.TicksPerSecond != 0)
            return CronResult.Fail($"An interval of {interval} has fractions of a second.");

        var seconds = (long)interval.TotalSeconds;
        var notes = new List<ImportNote>();
        var off = (long)offset.TotalSeconds;

        string cron;

        if (seconds < 60 && 60 % seconds == 0)
            cron = $"{off % seconds}/{seconds} * * * * *";
        else if (seconds % 60 == 0 && seconds < 3600 && 3600 % seconds == 0)
            cron = $"{off % 60} {off / 60 % (seconds / 60)}/{seconds / 60} * * * *";
        else if (seconds % 3600 == 0 && seconds < 86400 && 86400 % seconds == 0)
            cron = $"{off % 60} {off / 60 % 60} {off / 3600 % (seconds / 3600)}/{seconds / 3600} * * *";
        else if (seconds == 86400)
            cron = $"{off % 60} {off / 60 % 60} {off / 3600 % 24} * * *";
        else if (seconds == 7 * 86400)
            cron = $"{off % 60} {off / 60 % 60} {off / 3600 % 24} * * {off / 86400 % 7}";
        else
        {
            // The nearest whole unit that cron can repeat on.
            var approx = Approximate(seconds);

            notes.Add(new ImportNote(ImportNoteLevel.Attention,
                $"An interval of {Describe(interval)} cannot be written as a cron; the job runs every {Describe(TimeSpan.FromSeconds(approx))} instead. Change the schedule if that is not close enough."));

            return FromInterval(TimeSpan.FromSeconds(approx), TimeSpan.Zero) with { Notes = [.. notes] };
        }

        return Finish(cron, null, notes);
    }

    /// <summary>
    /// Error of a six part cron, or null when Milvaion accepts it.
    /// </summary>
    public static string Validate(string cron) => ZonedCron.TryParse(cron, out var parsed) && parsed.GetNextOccurrence(DateTime.UtcNow) != null
        ? null
        : $"'{cron}' is not a cron Milvaion can run.";

    /// <summary>
    /// A time zone id as Milvaion stores it: IANA. Windows ids (Hangfire, Quartz) are converted.
    /// </summary>
    /// <returns>The IANA id, or null when it is unknown.</returns>
    public static string NormalizeTimeZone(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return null;

        id = id.Trim();

        if (id is "UTC" or "Etc/UTC" or "Etc/GMT" or "GMT" or "Coordinated Universal Time" or "Z")
            return ScheduledJob.DefaultTimeZoneId;

        if (ZonedCron.IsValidTimeZoneId(id))
            return id;

        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana) && ZonedCron.IsValidTimeZoneId(iana))
            return iana;

        return null;
    }

    /// <summary>
    /// Reads a Go duration (1h30m, 90s) or an ISO 8601 one (PT1H30M) or protobuf seconds ("3600s").
    /// </summary>
    public static bool TryParseGoDuration(string text, out TimeSpan duration)
    {
        duration = TimeSpan.Zero;

        if (string.IsNullOrWhiteSpace(text))
            return false;

        text = text.Trim();

        if (text.StartsWith('P') || text.StartsWith('p'))
        {
            try
            {
                duration = System.Xml.XmlConvert.ToTimeSpan(text.ToUpperInvariant());
                return duration > TimeSpan.Zero;
            }
            catch (FormatException)
            {
                return false;
            }
        }

        var matches = GoDurationPart().Matches(text);

        if (matches.Count == 0 || string.Concat(matches.Select(m => m.Value)) != text)
            return false;

        foreach (Match match in matches)
        {
            var value = double.Parse(match.Groups["value"].Value, CultureInfo.InvariantCulture);

            duration += match.Groups["unit"].Value switch
            {
                "h" => TimeSpan.FromHours(value),
                "m" => TimeSpan.FromMinutes(value),
                "s" => TimeSpan.FromSeconds(value),
                "ms" => TimeSpan.FromMilliseconds(value),
                "d" => TimeSpan.FromDays(value),
                _ => TimeSpan.Zero
            };
        }

        return duration > TimeSpan.Zero;
    }

    /// <summary>
    /// A duration in words: "90 minutes", "2 hours".
    /// </summary>
    public static string Describe(TimeSpan span)
    {
        if (span.TotalSeconds < 120)
            return $"{span.TotalSeconds:0} seconds";

        if (span.TotalMinutes < 120 && span.TotalMinutes % 1 == 0)
            return $"{span.TotalMinutes:0} minutes";

        if (span.TotalHours < 48 && span.TotalHours % 1 == 0)
            return $"{span.TotalHours:0} hours";

        if (span.TotalDays % 1 == 0)
            return $"{span.TotalDays:0} days";

        return span.ToString();
    }

    private static long Approximate(long seconds)
    {
        long[] steps = [1, 2, 3, 4, 5, 6, 10, 12, 15, 20, 30, 60, 120, 180, 240, 300, 360, 600, 720, 900, 1200, 1800, 3600, 7200, 10800, 14400, 21600, 28800, 43200, 86400, 604800];

        return steps.MinBy(s => Math.Abs(s - seconds));
    }

    private static bool DropYear(string year, List<ImportNote> notes)
    {
        if (year is "*" or "?" or "")
            return true;

        // A schedule limited to years: the years drop out, so the job keeps running after them.
        notes.Add(new ImportNote(ImportNoteLevel.Attention,
            $"The schedule is limited to the year(s) '{year}'. Milvaion cron has no year field, so the job is created disabled; switch it off after the last run or delete it."));

        return true;
    }

    private static bool IsRestricted(string field) => field is not ("*" or "?");

    /// <summary>
    /// Quartz numbers days of the week 1 (Sunday) to 7 (Saturday); Cronos 0 (Sunday) to 6. Names stay as they are.
    /// </summary>
    private static string QuartzDayOfWeek(string field)
    {
        if (field is "?" or "*")
            return "*";

        // "L" alone is Saturday, the last day of the week.
        if (field == "L")
            return "6";

        return QuartzDayNumber().Replace(field, m =>
        {
            var number = int.Parse(m.Value, CultureInfo.InvariantCulture);

            // After '#' comes the week of the month, after '/' the step: neither is a day.
            if (m.Index > 0 && field[m.Index - 1] is '#' or '/')
                return m.Value;

            if (number is < 1 or > 7)
                throw new FormatException($"{number} is not a Quartz day of the week (1-7).");

            return (number - 1).ToString(CultureInfo.InvariantCulture);
        });
    }

    private static CronResult Finish(string cron, string zone, List<ImportNote> notes)
    {
        cron = cron.Replace('?', '*');

        var error = Validate(cron);

        if (error != null)
            return new CronResult(null, zone, [.. notes, new ImportNote(ImportNoteLevel.Unsupported, error)]);

        string iana = null;

        if (zone != null)
        {
            iana = NormalizeTimeZone(zone);

            if (iana == null)
                notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The time zone '{zone}' is not known; the schedule runs in UTC until you set one."));
        }

        return new CronResult(cron, iana, notes);
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"^(CRON_TZ|TZ)=(?<zone>\S+)\s+")]
    private static partial Regex ZonePrefix();

    [GeneratedRegex(@"\d+")]
    private static partial Regex QuartzDayNumber();

    [GeneratedRegex(@"(?<value>\d+(\.\d+)?)(?<unit>ms|h|m|s|d)")]
    private static partial Regex GoDurationPart();
}
