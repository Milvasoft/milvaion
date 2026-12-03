using System.Text.RegularExpressions;

namespace Milvaion.Application.Importing.Sources;

/// <summary>
/// Reads crontab files: user crontabs (<c>crontab -l</c>) and system ones (<c>/etc/crontab</c>, <c>/etc/cron.d/*</c>)
/// with a user name after the schedule, environment lines, <c>CRON_TZ</c> and the <c>@daily</c> family.
/// </summary>
public static partial class CrontabImporter
{
    private static readonly HashSet<string> _systemUsers = ["root", "www-data", "nobody", "daemon", "postgres", "mysql", "nginx", "apache", "ubuntu", "ec2-user", "admin", "app", "deploy", "backup", "cron", "operator", "redis", "jenkins", "git"];

    /// <summary>
    /// Reads the files into the context.
    /// </summary>
    public static void Read(IReadOnlyList<ImportFile> files, ImportContext context)
    {
        foreach (var file in files.Where(f => !string.IsNullOrWhiteSpace(f.Content)))
            ReadFile(file, context);
    }

    private static void ReadFile(ImportFile file, ImportContext context)
    {
        var lines = file.Content.Replace("\r\n", "\n").Split('\n');
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);
        var zone = context.DefaultTimeZone;
        var fileLabel = string.IsNullOrWhiteSpace(file.Name) ? "crontab" : Path.GetFileName(file.Name);
        var system = IsSystem(file, lines, context.Options.CrontabFormat);

        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].Trim();

            // A line that ends with a backslash does not continue in crontab, but people write them; keep them whole.
            while (line.EndsWith('\\') && index + 1 < lines.Length)
                line = line[..^1] + " " + lines[++index].Trim();

            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            var assignment = Assignment().Match(line);

            if (assignment.Success && !line.StartsWith('@') && !char.IsDigit(line[0]) && line[0] != '*')
            {
                var name = assignment.Groups["name"].Value;
                var value = assignment.Groups["value"].Value.Trim().Trim('"', '\'');

                if (name is "CRON_TZ" or "TZ")
                {
                    zone = CronConversion.NormalizeTimeZone(value) ?? zone;

                    if (CronConversion.NormalizeTimeZone(value) == null)
                        context.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"{fileLabel} line {index + 1}: the time zone '{value}' is not known; the jobs after it run in {zone}."));
                }
                else if (name is "MAILTO" or "MAILFROM")
                {
                    context.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"{fileLabel} sent output by mail ({name}). Milvaion keeps the output in the occurrence log; set up alerts for failures instead."));
                }
                else if (ImportSecrets.IsSensitiveKey(name) || ImportSecrets.LooksLikeCredential(value))
                {
                    // One secret per variable of the file, whichever entries use it.
                    environment[name] = context.Secrets.Replace(value, $"the environment variable {name} of {fileLabel}", null, [fileLabel, name]);
                }
                else
                {
                    environment[name] = value;
                }

                continue;
            }

            ReadEntry(line, index + 1, fileLabel, system, new Dictionary<string, string>(environment), zone, context);
        }
    }

    private static bool IsSystem(ImportFile file, string[] lines, string format)
    {
        if (string.Equals(format, "system", StringComparison.OrdinalIgnoreCase))
            return true;

        if (string.Equals(format, "user", StringComparison.OrdinalIgnoreCase))
            return false;

        var name = file.Name?.Replace('\\', '/') ?? string.Empty;

        if (name.EndsWith("/etc/crontab", StringComparison.Ordinal) || name.Contains("/cron.d/", StringComparison.Ordinal) || name.Equals("crontab", StringComparison.Ordinal) && lines.Any(l => l.Contains("run-parts", StringComparison.Ordinal)))
            return true;

        // Each entry's word after the schedule: a known account name in most of them means a system crontab.
        var words = lines.Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#') && !Assignment().IsMatch(l)).Select(l =>
        {
            var parts = l.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var skip = l.StartsWith('@') ? 1 : 5;

            return parts.Length > skip + 1 ? parts[skip] : null;
        }).Where(w => w != null).ToList();

        return words.Count > 0 && words.Count(w => _systemUsers.Contains(w)) * 2 > words.Count;
    }

    private static void ReadEntry(string line, int number, string fileLabel, bool system, Dictionary<string, string> environment, string zone, ImportContext context)
    {
        var parts = line.Split((char[])[' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        var timeFields = line.StartsWith('@') ? 1 : 5;
        var originalId = $"{fileLabel}:{number}";

        if (parts.Length <= timeFields + (system ? 1 : 0))
        {
            var bad = context.Add(ImportItemKind.Job, originalId, $"{fileLabel} line {number}");
            bad.Notes.Add(new ImportNote(ImportNoteLevel.Unsupported, $"Line {number} is not a crontab entry: it has no command."));
            return;
        }

        var schedule = string.Join(' ', parts[..timeFields]);
        var user = system ? parts[timeFields] : null;
        var command = RestOfLine(line, timeFields + (system ? 1 : 0));

        var name = $"{fileLabel}: {ImportParsing.Shorten(ImportSecrets.Mask(command), 80)}";
        var item = context.Add(ImportItemKind.Job, originalId, name);
        var cron = CronConversion.FromUnix(schedule);

        item.Notes.AddRange(cron.Notes);

        if (!cron.Ok)
            return;

        var job = context.NewJob(item.OriginalId, item.Name);

        job.Cron = cron.Cron;
        job.TimeZoneId = cron.TimeZoneId ?? zone;
        job.Description = $"Imported from {fileLabel}, line {number}{(user != null ? $", run as {user}" : string.Empty)}.";

        if (command.Contains('%'))
        {
            item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "The command uses '%', which crontab turns into new lines and standard input. Check the command in commands.json."));
        }

        MapCommand(command, environment, job, item, context, [fileLabel, number.ToString(System.Globalization.CultureInfo.InvariantCulture)], $"From {fileLabel}, line {number}.");

        if (user is not null and not "root")
            item.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"The entry ran as '{user}'. The Command worker runs commands as its own user."));

        item.Job = job;
        item.Summary = $"{(job.JobName == CommandMapping.HttpJobName ? "HTTP" : "Command")} · {schedule}{(job.TimeZoneId != ScheduledJob.DefaultTimeZoneId ? $" ({job.TimeZoneId})" : string.Empty)}";
    }

    /// <summary>
    /// Maps a shell command to an HTTP job when it only calls one address with curl or wget, and to a Command worker job
    /// otherwise.
    /// </summary>
    internal static void MapCommand(string command, IReadOnlyDictionary<string, string> environment, ImportJobSpec job, ImportPlanItem item, ImportContext context, string[] nameParts, string description)
    {
        var notes = new List<ImportNote>();
        var http = CommandMapping.TryHttp(command, context.Secrets, item.Key, nameParts, notes);

        if (http != null)
        {
            job.WorkerId = context.Workers.Http ?? "http-worker";
            job.JobName = CommandMapping.HttpJobName;
            job.JobData = http;
            item.Notes.AddRange(notes);
            item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The command only called an address, so it runs on the HTTP worker."));

            if (context.Workers.Http == null)
                item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "No HTTP worker is registered; the job is assigned to 'http-worker'."));

            return;
        }

        var name = CommandMapping.CommandName(context.SourceName, string.Join('-', nameParts));
        var mapped = CommandMapping.Shell(name, command, environment.Where(e => e.Key is not ("SHELL" or "PATH" or "HOME" or "LOGNAME")).ToDictionary(e => e.Key, e => e.Value), description,
                                          context.Secrets, item.Key, nameParts);

        if (environment.TryGetValue("PATH", out var path))
        {
            mapped.Definition["Environment"] ??= new System.Text.Json.Nodes.JsonObject();
            mapped.Definition["Environment"]!["PATH"] = path.Replace("{", "{{").Replace("}", "}}");
        }

        context.Commands.Add(mapped);

        job.WorkerId = context.Workers.Command ?? "command-worker";
        job.JobName = CommandMapping.CommandJobName;
        job.JobData = mapped.JobData;

        item.Notes.Add(new ImportNote(ImportNoteLevel.Attention,
            $"The Command worker runs only the commands in its configuration. Add '{name}' from commands.json to it, then enable the job."));

        if (context.Workers.Command == null)
            item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "No Command worker is registered; the job is assigned to 'command-worker'."));
    }

    private static string RestOfLine(string line, int skipWords)
    {
        var index = 0;

        for (var word = 0; word < skipWords; word++)
        {
            while (index < line.Length && char.IsWhiteSpace(line[index]))
                index++;

            while (index < line.Length && !char.IsWhiteSpace(line[index]))
                index++;
        }

        return line[index..].Trim();
    }

    [GeneratedRegex(@"^(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*(?<value>.*)$")]
    private static partial Regex Assignment();
}
