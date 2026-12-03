using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Importing.Sources;

/// <summary>
/// Reads Temporal schedules from <c>temporal schedule list --output json</c> (or jsonl) and
/// <c>temporal schedule describe --schedule-id … --output json</c>. Only schedules are imported: the workflows they
/// start are code, which an import cannot bring over.
/// </summary>
public static class TemporalImporter
{
    /// <summary>
    /// Reads the files into the context.
    /// </summary>
    public static void Read(IReadOnlyList<ImportFile> files, ImportContext context)
    {
        var schedules = new List<(JsonObject Schedule, string FileName)>();

        foreach (var file in files.Where(f => !string.IsNullOrWhiteSpace(f.Content)))
        {
            var text = file.Content.Trim();

            // jsonl: one object per line.
            if (text.StartsWith('{') && text.Contains("\n{", StringComparison.Ordinal))
            {
                foreach (var line in text.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith('{')))
                {
                    if (ImportParsing.Json(line, file.Name) is JsonObject entry)
                        schedules.Add((entry, file.Name));
                }

                continue;
            }

            switch (ImportParsing.Json(text, file.Name))
            {
                case JsonArray list:
                    schedules.AddRange(list.OfType<JsonObject>().Select(s => (s, file.Name)));
                    break;
                case JsonObject obj when obj["schedules"] is JsonArray list:
                    schedules.AddRange(list.OfType<JsonObject>().Select(s => (s, file.Name)));
                    break;
                case JsonObject obj:
                    schedules.Add((obj, file.Name));
                    break;
            }
        }

        if (schedules.Count == 0)
            throw new ImportException("No Temporal schedule was found. Use the output of 'temporal schedule list --output json' or 'temporal schedule describe --output json'.");

        foreach (var (schedule, fileName) in schedules)
            ReadSchedule(schedule, fileName, context);

        context.Notes.Add(new ImportNote(ImportNoteLevel.Unsupported,
            "Only Temporal schedules are imported. The workflows they start are code that runs on Temporal workers; it cannot be imported. Each job is created disabled with the workflow type and task queue, and needs a Milvaion worker that does that work."));
    }

    private static void ReadSchedule(JsonObject entry, string fileName, ImportContext context)
    {
        // describe: { schedule: { spec, action, policies, state }, info }; list: { scheduleId, info: { spec, workflowType, paused, notes } }.
        var schedule = entry["schedule"] as JsonObject;
        var info = entry["info"] as JsonObject;
        var spec = schedule?["spec"] as JsonObject ?? info?["spec"] as JsonObject ?? [];
        var start = schedule?["action"]?["startWorkflow"] as JsonObject;
        var state = schedule?["state"] as JsonObject;
        var policies = schedule?["policies"] as JsonObject;

        var id = entry.Text("scheduleId") ?? entry.Text("ScheduleId") ?? entry.Text("id") ?? start?.Text("workflowId")
                 ?? Path.GetFileNameWithoutExtension(fileName ?? "schedule");
        var workflowType = start?["workflowType"].Text("name") ?? info?["workflowType"].Text("name");
        var taskQueue = start?["taskQueue"].Text("name");
        var paused = state?.Bool("paused") ?? info?.Bool("paused") ?? false;
        var notes = state?.Text("notes") ?? info?.Text("notes");

        var schedules = Schedules(spec);

        if (schedules.Count == 0)
        {
            var empty = context.Add(ImportItemKind.Job, id, id);
            empty.Notes.Add(new ImportNote(ImportNoteLevel.Unsupported, "The schedule has no calendar, interval or cron spec."));
            return;
        }

        for (var i = 0; i < schedules.Count; i++)
        {
            var (description, cron) = schedules[i];
            var originalId = schedules.Count == 1 ? id : $"{id}/{i + 1}";
            var item = context.Add(ImportItemKind.Job, originalId, schedules.Count == 1 ? id : $"{id} ({i + 1})");

            item.Notes.AddRange(cron.Notes);

            if (!cron.Ok)
                continue;

            var job = context.NewJob(item.OriginalId, item.Name);
            var jobName = workflowType == null ? "TemporalWorkflowJob" : HangfireImporter.StubName(workflowType, null, context);

            job.Cron = cron.Cron;
            job.TimeZoneId = CronConversion.NormalizeTimeZone(spec.Text("timezoneName")) ?? cron.TimeZoneId ?? ScheduledJob.DefaultTimeZoneId;
            job.WorkerId = !string.IsNullOrWhiteSpace(context.Options.TargetWorkerId) ? context.Workers.Target : taskQueue != null ? CommandMapping.CommandName(taskQueue) : context.Workers.Target;
            job.JobName = jobName;
            job.Description = ImportParsing.Shorten($"Imported from the Temporal schedule '{id}' ({description}): starts {workflowType ?? "a workflow"}{(taskQueue != null ? $" on the task queue '{taskQueue}'" : string.Empty)}.{(string.IsNullOrWhiteSpace(notes) ? string.Empty : " " + notes)}", 1000);

            var data = new JsonObject
            {
                ["workflowType"] = workflowType,
                ["taskQueue"] = taskQueue,
                ["workflowId"] = start?.Text("workflowId"),
            };

            if (start?["input"]?["payloads"] is JsonArray payloads && payloads.Count > 0)
                data["input"] = Payloads(payloads, item);

            context.Secrets.ScrubObject(data, $"the input of the schedule '{id}'", item.Key, [id]);
            job.JobData = data;

            if (taskQueue != null)
                job.Tags.Add($"task-queue:{taskQueue}");

            if (spec.Text("timezoneName") is { Length: > 0 } zone && CronConversion.NormalizeTimeZone(zone) == null)
                item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The time zone '{zone}' is not known; the job runs in UTC."));

            if (paused)
            {
                job.IsActive = false;
                item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The schedule was paused, so the job is created disabled."));
            }

            Policies(policies, job, item);
            Limits(spec, state, start, job, item);

            if (workflowType == null)
                item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "The export does not name the workflow type; set the job type of the worker that does the work."));

            if (taskQueue == null)
                item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "The list output has no task queue or input. Export the schedule with 'temporal schedule describe' for them."));

            if (!context.Stubs.Any(s => s.ClassName == jobName))
                context.Stubs.Add(new StubJob(jobName, workflowType ?? "Temporal workflow", null, data["input"] != null ? [("Input", "System.Text.Json.JsonElement")] : [], $"Started by the Temporal schedule '{id}'."));

            if (context.WorkerOffers(job.WorkerId, jobName))
                item.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"The worker '{job.WorkerId}' already offers {jobName}."));
            else
                item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"Needs a worker: the workflow {workflowType ?? "(unknown)"} cannot be imported. Implement {jobName} (stubs/{jobName}.cs) on the worker '{job.WorkerId}', or call Temporal from it, then enable the job."));

            item.Job = job;
            item.Summary = $"{workflowType ?? "workflow"}{(taskQueue != null ? $" @ {taskQueue}" : string.Empty)} · {description}";
        }
    }

    private static List<(string Description, CronResult Cron)> Schedules(JsonObject spec)
    {
        var result = new List<(string, CronResult)>();

        foreach (var calendar in (spec["structuredCalendar"] as JsonArray ?? []).OfType<JsonObject>())
            result.Add(("calendar", StructuredCalendar(calendar)));

        foreach (var calendar in (spec["calendar"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var year = calendar.Text("year") ?? "*";
            var expression = $"{calendar.Text("second") ?? "0"} {calendar.Text("minute") ?? "0"} {calendar.Text("hour") ?? "0"} {calendar.Text("dayOfMonth") ?? "*"} {calendar.Text("month") ?? "*"} {calendar.Text("dayOfWeek") ?? "*"}{(year == "*" ? string.Empty : " " + year)}";

            result.Add(("calendar", CronConversion.FromUnix(expression, allowSeconds: true, vixieDays: true)));
        }

        foreach (var interval in (spec["interval"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var every = CronConversion.TryParseGoDuration(interval.Text("interval"), out var span) ? span : TimeSpan.Zero;
            var phase = CronConversion.TryParseGoDuration(interval.Text("phase"), out var offset) ? offset : TimeSpan.Zero;

            result.Add(($"every {CronConversion.Describe(every)}", CronConversion.FromInterval(every, phase)));
        }

        foreach (var cron in (spec["cronString"] as JsonArray ?? []).Select(c => c.Text()).Where(c => !string.IsNullOrWhiteSpace(c)))
            result.Add((cron, CronConversion.FromUnix(cron, allowSeconds: true, vixieDays: true)));

        return result;
    }

    /// <summary>
    /// A structured calendar spec: each field a list of ranges <c>{ start, end, step }</c>. Missing fields mean 0 for
    /// second, minute and hour, and every value for the others.
    /// </summary>
    private static CronResult StructuredCalendar(JsonObject calendar)
    {
        string Field(string name, string fallback, int min, int max)
        {
            if (calendar[name] is not JsonArray { Count: > 0 } ranges)
                return fallback;

            if (ranges.Count == 1 && ranges[0] is JsonObject only && (only.Long("start") ?? 0) <= min && (only.Long("end") ?? 0) >= max && (only.Long("step") ?? 1) <= 1)
                return "*";

            return string.Join(',', ranges.OfType<JsonObject>().Select(r =>
            {
                var start = r.Long("start") ?? 0;
                var end = r.Long("end") ?? start;
                var step = r.Long("step") ?? 1;
                var range = end > start ? $"{start}-{end}" : start.ToString(CultureInfo.InvariantCulture);

                return step > 1 ? $"{(end > start ? range : $"{start}")}/{step}" : range;
            }));
        }

        var year = Field("year", "*", 0, 0);
        var expression = $"{Field("second", "0", 0, 59)} {Field("minute", "0", 0, 59)} {Field("hour", "0", 0, 23)} {Field("dayOfMonth", "*", 1, 31)} {Field("month", "*", 1, 12)} {Field("dayOfWeek", "*", 0, 6)}{(year == "*" ? string.Empty : " " + year)}";

        return CronConversion.FromUnix(expression, allowSeconds: true, vixieDays: true);
    }

    private static JsonNode Payloads(JsonArray payloads, ImportPlanItem item)
    {
        var values = new JsonArray();

        foreach (var payload in payloads.OfType<JsonObject>())
        {
            var encoding = Decode(payload["metadata"].Text("encoding"));
            var data = payload.Text("data");

            switch (encoding)
            {
                case "json/plain":
                    try
                    {
                        values.Add(data == null ? null : JsonNode.Parse(Decode(data) ?? "null"));
                    }
                    catch (JsonException)
                    {
                        values.Add(null);
                        item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "An input payload is not valid JSON; set it by hand."));
                    }

                    break;
                case "binary/null":
                    values.Add(null);
                    break;
                default:
                    values.Add(null);
                    item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"An input payload is encoded as '{encoding ?? "unknown"}' (encrypted or binary), which the import does not read. Set it by hand."));
                    break;
            }
        }

        return values.Count == 1 ? values[0]?.DeepClone() : values;
    }

    private static string Decode(string base64)
    {
        if (string.IsNullOrEmpty(base64))
            return null;

        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(base64));
        }
        catch (FormatException)
        {
            return base64;
        }
    }

    private static void Policies(JsonObject policies, ImportJobSpec job, ImportPlanItem item)
    {
        var overlap = policies?.Text("overlapPolicy") ?? "SCHEDULE_OVERLAP_POLICY_SKIP";

        switch (overlap.Replace("SCHEDULE_OVERLAP_POLICY_", string.Empty))
        {
            case "SKIP" or "UNSPECIFIED":
                job.ConcurrencyPolicy = ConcurrentExecutionPolicy.Skip;
                break;
            case "BUFFER_ONE" or "BUFFER_ALL":
                job.ConcurrencyPolicy = ConcurrentExecutionPolicy.Queue;
                item.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"{overlap} buffered runs while one was active; Milvaion queues them."));
                break;
            default:
                job.ConcurrencyPolicy = ConcurrentExecutionPolicy.Queue;
                item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"{overlap} cancelled, terminated or overlapped runs; Milvaion queues them instead."));
                break;
        }

        if (CronConversion.TryParseGoDuration(policies?.Text("catchupWindow"), out var catchup) && catchup < TimeSpan.FromMinutes(5))
            job.MissedRunPolicy = MissedRunPolicy.Skip;

        if (policies?.Bool("pauseOnFailure") == true)
            item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The schedule paused after a failure. Turn on auto-disable on the job for the same."));
    }

    private static void Limits(JsonObject spec, JsonObject state, JsonObject start, ImportJobSpec job, ImportPlanItem item)
    {
        if (state?.Bool("limitedActions") == true)
            item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The schedule had {state.Text("remainingActions") ?? "a limited number of"} actions left. Milvaion runs until the job is disabled."));

        if (spec["excludeStructuredCalendar"] is JsonArray { Count: > 0 } || spec["excludeCalendar"] is JsonArray { Count: > 0 })
            item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "The schedule excluded calendar times. Create an exclusion calendar for the days and add it to the job."));

        if (spec.Text("endTime") is { } end)
            item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The schedule ended at {end}. Milvaion jobs have no end time; disable the job then."));

        if (spec.Text("jitter") is { } jitter && jitter != "0s")
            item.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"The schedule had a jitter of {jitter}; Milvaion runs on time."));

        if (CronConversion.TryParseGoDuration(start?.Text("workflowExecutionTimeout") ?? start?.Text("workflowRunTimeout"), out var timeout))
            job.ExecutionTimeoutSeconds = (int)Math.Min(timeout.TotalSeconds, int.MaxValue);
    }
}
