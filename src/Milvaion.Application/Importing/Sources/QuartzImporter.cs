using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace Milvaion.Application.Importing.Sources;

/// <summary>
/// Reads Quartz.NET jobs from <c>quartz_jobs.xml</c> (job scheduling data 2.0) or from exports of the QRTZ_* tables
/// (CSV or JSON, one file per table named after it, or one JSON object keyed by table name).
/// </summary>
public static class QuartzImporter
{
    private sealed class QuartzJob
    {
        public string Name { get; init; }
        public string Group { get; init; }
        public string Type { get; set; }
        public string Description { get; set; }
        public bool NonConcurrent { get; set; }
        public JsonObject Data { get; set; } = [];
        public bool DataInBlob { get; set; }
        public List<QuartzTrigger> Triggers { get; } = [];
        public string Key => $"{Group}.{Name}";
    }

    private sealed class QuartzTrigger
    {
        public string Name { get; init; }
        public string Group { get; init; }
        public string Kind { get; set; }
        public string Cron { get; set; }
        public string TimeZone { get; set; }
        public long? RepeatCount { get; set; }
        public long? RepeatIntervalMs { get; set; }
        public long? Interval { get; set; }
        public string IntervalUnit { get; set; }
        public DateTime? Start { get; set; }
        public DateTime? End { get; set; }
        public bool Paused { get; set; }
        public string Description { get; set; }
        public string Calendar { get; set; }
        public string Key => $"{Group}.{Name}";
    }

    /// <summary>
    /// Reads the files into the context.
    /// </summary>
    public static void Read(IReadOnlyList<ImportFile> files, ImportContext context)
    {
        var jobs = new Dictionary<string, QuartzJob>(StringComparer.Ordinal);
        var tables = new Dictionary<string, List<Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);

        foreach (var file in files.Where(f => !string.IsNullOrWhiteSpace(f.Content)))
        {
            var text = file.Content.TrimStart('﻿', ' ', '\r', '\n', '\t');

            if (text.StartsWith('<'))
            {
                ReadXml(ImportParsing.Xml(file.Content, file.Name), jobs);
            }
            else if (ImportParsing.LooksLikeJson(text))
            {
                var root = ImportParsing.Json(file.Content, file.Name);

                if (root is JsonObject obj)
                {
                    foreach (var (key, value) in obj)
                    {
                        if (value is JsonArray rows && Table(key) is { } table)
                            Add(tables, table, rows);
                    }
                }
                else if (root is JsonArray rows && Table(file.Name) is { } table)
                {
                    Add(tables, table, rows);
                }
                else
                {
                    throw new ImportException($"{ImportParsing.Describe(file.Name)} is not a QRTZ table export. Name the file after the table, for example QRTZ_TRIGGERS.json.");
                }
            }
            else
            {
                var table = Table(file.Name) ?? throw new ImportException($"{ImportParsing.Describe(file.Name)} is not a QRTZ table export. Name the file after the table, for example QRTZ_CRON_TRIGGERS.csv.");

                tables.TryAdd(table, []);
                tables[table].AddRange(ImportParsing.Csv(file.Content));
            }
        }

        if (tables.Count > 0)
            ReadTables(tables, jobs, context);

        if (jobs.Count == 0)
            throw new ImportException("No Quartz job was found. Upload quartz_jobs.xml, or the QRTZ_JOB_DETAILS and QRTZ_TRIGGERS tables with QRTZ_CRON_TRIGGERS and QRTZ_SIMPLE_TRIGGERS.");

        foreach (var job in jobs.Values)
            ReadJob(job, context);

        context.Notes.Add(new ImportNote(ImportNoteLevel.Info,
            $"Quartz jobs are .NET classes; their code cannot be imported. The jobs are created disabled on the worker '{context.Workers.Target}', and a C# stub per job type is in the download."));
    }

    private static void Add(Dictionary<string, List<Dictionary<string, string>>> tables, string table, JsonArray rows)
    {
        tables.TryAdd(table, []);
        tables[table].AddRange(rows.OfType<JsonObject>().Select(r => r.ToDictionary(p => p.Key, p => p.Value is JsonValue ? p.Value.Text() : p.Value?.ToJsonString(), StringComparer.OrdinalIgnoreCase)));
    }

    private static string Table(string name)
    {
        var lower = (name ?? string.Empty).ToLowerInvariant();

        foreach (var table in new[] { "job_details", "cron_triggers", "simple_triggers", "simprop_triggers", "paused_trigger_grps", "triggers" })
        {
            if (lower.Contains(table, StringComparison.Ordinal))
                return table;
        }

        return null;
    }

    #region XML

    private static void ReadXml(XDocument document, Dictionary<string, QuartzJob> jobs)
    {
        string Value(XElement element, string name) => element?.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim();

        var schedules = document.Descendants().Where(e => e.Name.LocalName == "schedule");

        foreach (var schedule in schedules)
        {
            foreach (var element in schedule.Elements().Where(e => e.Name.LocalName == "job"))
            {
                var job = new QuartzJob
                {
                    Name = Value(element, "name"),
                    Group = Value(element, "group") ?? "DEFAULT",
                    Type = Value(element, "job-type"),
                    Description = Value(element, "description"),
                };

                foreach (var entry in element.Descendants().Where(e => e.Name.LocalName == "entry"))
                {
                    var key = Value(entry, "key");

                    if (key != null)
                        job.Data[key] = Value(entry, "value");
                }

                jobs[job.Key] = job;
            }

            foreach (var element in schedule.Elements().Where(e => e.Name.LocalName == "trigger"))
            {
                var inner = element.Elements().FirstOrDefault();

                if (inner == null)
                    continue;

                var trigger = new QuartzTrigger
                {
                    Name = Value(inner, "name"),
                    Group = Value(inner, "group") ?? "DEFAULT",
                    Kind = inner.Name.LocalName switch
                    {
                        "cron" => "CRON",
                        "simple" => "SIMPLE",
                        "calendar-interval" => "CAL_INT",
                        _ => inner.Name.LocalName.ToUpperInvariant()
                    },
                    Cron = Value(inner, "cron-expression"),
                    TimeZone = Value(inner, "time-zone"),
                    RepeatCount = long.TryParse(Value(inner, "repeat-count"), out var count) ? count : null,
                    RepeatIntervalMs = long.TryParse(Value(inner, "repeat-interval"), out var interval) ? interval : null,
                    Interval = long.TryParse(Value(inner, "repeat-interval"), out var calendarInterval) ? calendarInterval : null,
                    IntervalUnit = Value(inner, "repeat-interval-unit"),
                    Start = DateTime.TryParse(Value(inner, "start-time"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start) ? start : null,
                    End = DateTime.TryParse(Value(inner, "end-time"), CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var end) ? end : null,
                    Description = Value(inner, "description"),
                    Calendar = Value(inner, "calendar-name"),
                };

                var jobKey = $"{Value(inner, "job-group") ?? "DEFAULT"}.{Value(inner, "job-name")}";

                if (jobs.TryGetValue(jobKey, out var job))
                    job.Triggers.Add(trigger);
            }
        }
    }

    #endregion

    #region Tables

    private static void ReadTables(Dictionary<string, List<Dictionary<string, string>>> tables, Dictionary<string, QuartzJob> jobs, ImportContext context)
    {
        string Get(Dictionary<string, string> row, string column) => row.GetValueOrDefault(column) is { Length: > 0 } value && value != "NULL" ? value : null;

        foreach (var row in tables.GetValueOrDefault("job_details") ?? [])
        {
            var job = new QuartzJob
            {
                Name = Get(row, "JOB_NAME"),
                Group = Get(row, "JOB_GROUP") ?? "DEFAULT",
                Type = Get(row, "JOB_CLASS_NAME"),
                Description = Get(row, "DESCRIPTION"),
                NonConcurrent = Bool(Get(row, "IS_NONCONCURRENT")),
                DataInBlob = Get(row, "JOB_DATA") != null,
            };

            if (job.Name != null)
                jobs[job.Key] = job;
        }

        var cron = (tables.GetValueOrDefault("cron_triggers") ?? []).ToDictionary(r => $"{Get(r, "TRIGGER_GROUP")}.{Get(r, "TRIGGER_NAME")}", r => r, StringComparer.Ordinal);
        var simple = (tables.GetValueOrDefault("simple_triggers") ?? []).ToDictionary(r => $"{Get(r, "TRIGGER_GROUP")}.{Get(r, "TRIGGER_NAME")}", r => r, StringComparer.Ordinal);
        var simprop = (tables.GetValueOrDefault("simprop_triggers") ?? []).ToDictionary(r => $"{Get(r, "TRIGGER_GROUP")}.{Get(r, "TRIGGER_NAME")}", r => r, StringComparer.Ordinal);
        var pausedGroups = (tables.GetValueOrDefault("paused_trigger_grps") ?? []).Select(r => Get(r, "TRIGGER_GROUP")).Where(g => g != null).ToHashSet(StringComparer.Ordinal);

        foreach (var row in tables.GetValueOrDefault("triggers") ?? [])
        {
            var trigger = new QuartzTrigger
            {
                Name = Get(row, "TRIGGER_NAME"),
                Group = Get(row, "TRIGGER_GROUP") ?? "DEFAULT",
                Kind = Get(row, "TRIGGER_TYPE") ?? "BLOB",
                Description = Get(row, "DESCRIPTION"),
                Start = Time(Get(row, "START_TIME")),
                End = Time(Get(row, "END_TIME")),
                Calendar = Get(row, "CALENDAR_NAME"),
            };

            trigger.Paused = Get(row, "TRIGGER_STATE") is "PAUSED" or "PAUSED_BLOCKED" || pausedGroups.Contains(trigger.Group);

            if (cron.TryGetValue(trigger.Key, out var c))
            {
                trigger.Cron = Get(c, "CRON_EXPRESSION");
                trigger.TimeZone = Get(c, "TIME_ZONE_ID");
            }

            if (simple.TryGetValue(trigger.Key, out var s))
            {
                trigger.RepeatCount = long.TryParse(Get(s, "REPEAT_COUNT"), out var count) ? count : null;
                trigger.RepeatIntervalMs = long.TryParse(Get(s, "REPEAT_INTERVAL"), out var interval) ? interval : null;
            }

            if (simprop.TryGetValue(trigger.Key, out var p))
            {
                trigger.IntervalUnit = Get(p, "STR_PROP_1");
                trigger.Interval = long.TryParse(Get(p, "INT_PROP_1"), out var interval) ? interval : null;
                trigger.TimeZone ??= Get(p, "STR_PROP_2");
            }

            var jobKey = $"{Get(row, "JOB_GROUP") ?? "DEFAULT"}.{Get(row, "JOB_NAME")}";

            if (jobs.TryGetValue(jobKey, out var job))
                job.Triggers.Add(trigger);
            else
                context.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The trigger {trigger.Key} names the job {jobKey}, which is not in QRTZ_JOB_DETAILS. It is left out."));
        }
    }

    private static bool Bool(string value) => value is "1" or "true" or "True" or "TRUE" or "t" or "Y" or "y";

    /// <summary>
    /// Quartz.NET stores times as .NET ticks (UTC); Quartz for Java as milliseconds since 1970. Either, or a date text.
    /// </summary>
    private static DateTime? Time(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
        {
            if (number <= 0)
                return null;

            return number > 100_000_000_000_000 ? new DateTime(number, DateTimeKind.Utc) : DateTimeOffset.FromUnixTimeMilliseconds(number).UtcDateTime;
        }

        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var date) ? date : null;
    }

    #endregion

    private static void ReadJob(QuartzJob quartzJob, ImportContext context)
    {
        var type = (quartzJob.Type ?? "UnknownJob").Split(',')[0].Trim();
        var stubName = HangfireImporter.StubName(type, null, context);
        var data = (JsonObject)quartzJob.Data.DeepClone();

        if (!context.Stubs.Any(s => s.ClassName == stubName))
            context.Stubs.Add(new StubJob(stubName, type, "Execute", [.. data.Select(p => (ImportNames.Identifier(p.Key), "string"))], quartzJob.Description ?? $"Quartz job {quartzJob.Key}."));

        List<QuartzTrigger> triggers = quartzJob.Triggers.Count == 0 ? [null] : quartzJob.Triggers;

        foreach (var trigger in triggers)
        {
            var originalId = trigger == null ? quartzJob.Key : $"{quartzJob.Key}/{trigger.Key}";
            var name = trigger == null || quartzJob.Triggers.Count == 1 ? quartzJob.Key : $"{quartzJob.Key} ({trigger.Key})";
            var item = context.Add(ImportItemKind.Job, originalId, name);
            var job = context.NewJob(item.OriginalId, item.Name);
            var jobData = (JsonObject)data.DeepClone();

            context.Secrets.ScrubObject(jobData, $"the job data of {quartzJob.Key}", item.Key, [quartzJob.Key]);

            job.WorkerId = context.Workers.Target;
            job.JobName = stubName;
            job.JobData = jobData;
            job.Description = ImportParsing.Shorten($"Imported from the Quartz job {quartzJob.Key} ({type}).{(quartzJob.Description != null ? " " + quartzJob.Description : string.Empty)}", 1000);
            job.ConcurrencyPolicy = quartzJob.NonConcurrent ? ConcurrentExecutionPolicy.Skip : ConcurrentExecutionPolicy.Queue;
            job.TimeZoneId = ScheduledJob.DefaultTimeZoneId;

            if (!quartzJob.NonConcurrent)
                item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The job allowed concurrent runs (no [DisallowConcurrentExecution]); Milvaion queues a run while another is active."));

            if (quartzJob.DataInBlob)
                item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "The job data map is stored serialized in QRTZ_JOB_DETAILS.JOB_DATA, which the import does not read. Set the job data by hand."));

            if (trigger == null)
            {
                job.StepOnly = true;
                item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The job had no trigger; it is created without a schedule and runs when it is triggered."));
            }
            else if (!Schedule(trigger, job, item))
            {
                continue;
            }

            if (context.WorkerOffers(job.WorkerId, stubName))
                item.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"The worker '{job.WorkerId}' already offers {stubName}."));
            else
                item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"Needs a worker: port {type} into the job {stubName} (stubs/{stubName}.cs) on the worker '{job.WorkerId}', then enable the job."));

            item.Job = job;
            item.Summary = $"{type} · {(trigger == null ? "no trigger" : trigger.Cron ?? job.Cron ?? $"{trigger.Kind} trigger")}";
        }
    }

    private static bool Schedule(QuartzTrigger trigger, ImportJobSpec job, ImportPlanItem item)
    {
        if (trigger.Paused)
        {
            job.IsActive = false;
            item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The trigger was paused, so the job is created disabled."));
        }

        if (trigger.Calendar != null)
            item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The trigger used the Quartz calendar '{trigger.Calendar}'. Create an exclusion calendar with its days and add it to the job."));

        if (trigger.End is { } end)
            item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The trigger ended at {end:u}. Milvaion jobs have no end time; disable the job then."));

        CronResult cron;

        switch (trigger.Kind)
        {
            case "CRON":
                cron = CronConversion.FromQuartz(trigger.Cron);
                break;

            case "SIMPLE":
                var interval = TimeSpan.FromMilliseconds(trigger.RepeatIntervalMs ?? 0);

                if (trigger.RepeatCount == 0 || interval <= TimeSpan.Zero)
                {
                    job.StepOnly = trigger.Start == null || trigger.Start <= DateTime.UtcNow;
                    job.ExecuteAt = trigger.Start > DateTime.UtcNow ? trigger.Start : null;
                    item.Notes.Add(new ImportNote(ImportNoteLevel.Info, job.ExecuteAt != null ? $"A one-time trigger: the job runs once at {job.ExecuteAt:u}." : "A one-time trigger whose time has passed: the job is created without a schedule."));
                    return true;
                }

                cron = CronConversion.FromInterval(interval, TimeSpan.Zero);

                if (trigger.RepeatCount > 0)
                    cron.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The trigger repeated {trigger.RepeatCount} times and stopped. Milvaion repeats until the job is disabled."));

                if (!cron.NeedsAttention)
                    cron.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"Runs every {CronConversion.Describe(interval)} on the clock, not counted from the trigger's start time."));
                break;

            case "CAL_INT":
                cron = CalendarInterval(trigger);
                break;

            default:
                item.Notes.Add(new ImportNote(ImportNoteLevel.Unsupported, $"The {trigger.Kind} trigger {trigger.Key} has no Milvaion schedule. Write it as a cron and create the job by hand."));
                return false;
        }

        item.Notes.AddRange(cron.Notes);

        if (!cron.Ok)
            return false;

        job.Cron = cron.Cron;

        if (trigger.TimeZone != null)
        {
            job.TimeZoneId = CronConversion.NormalizeTimeZone(trigger.TimeZone) ?? ScheduledJob.DefaultTimeZoneId;

            if (CronConversion.NormalizeTimeZone(trigger.TimeZone) == null)
                item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The time zone '{trigger.TimeZone}' is not known; the job runs in UTC."));
        }

        return true;
    }

    private static CronResult CalendarInterval(QuartzTrigger trigger)
    {
        var every = trigger.Interval ?? 1;
        var start = trigger.Start ?? DateTime.UnixEpoch;

        return (trigger.IntervalUnit ?? "DAY").ToUpperInvariant() switch
        {
            "SECOND" => CronConversion.FromInterval(TimeSpan.FromSeconds(every), TimeSpan.Zero),
            "MINUTE" => CronConversion.FromInterval(TimeSpan.FromMinutes(every), TimeSpan.Zero),
            "HOUR" => CronConversion.FromInterval(TimeSpan.FromHours(every), TimeSpan.FromMinutes(start.Minute) + TimeSpan.FromSeconds(start.Second)),
            "DAY" when every == 1 => CronConversion.FromUnix($"{start.Minute} {start.Hour} * * *", vixieDays: false),
            "WEEK" when every == 1 => CronConversion.FromUnix($"{start.Minute} {start.Hour} * * {(int)start.DayOfWeek}", vixieDays: false),
            "MONTH" => CronConversion.FromUnix($"{start.Minute} {start.Hour} {start.Day} {(every == 1 ? "*" : $"{start.Month}/{every}")} *", vixieDays: false),
            "YEAR" when every == 1 => CronConversion.FromUnix($"{start.Minute} {start.Hour} {start.Day} {start.Month} *", vixieDays: false),
            var unit => CronResult.Fail($"A calendar interval of every {every} {unit.ToLowerInvariant()}s cannot be written as a cron.")
        };
    }
}
