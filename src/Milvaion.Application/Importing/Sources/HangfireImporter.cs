using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Importing.Sources;

/// <summary>
/// Reads Hangfire recurring jobs from an export of its storage:
/// <list type="bullet">
/// <item>the hash table of SQL Server (<c>[HangFire].[Hash]</c>) or Postgres (<c>hangfire.hash</c>) as CSV or JSON rows of key, field and value;</item>
/// <item>Redis hashes as JSON, <c>{ "recurring-job:&lt;id&gt;": { "Cron": …, "Job": … } }</c>;</item>
/// <item>a JSON list of recurring jobs (<c>Id, Cron, Queue, TimeZoneId, Job: { Type, Method, ParameterTypes, Arguments }</c>), as <c>GetRecurringJobs()</c> gives.</item>
/// </list>
/// </summary>
public static class HangfireImporter
{
    private const string Prefix = "recurring-job:";

    private static readonly HashSet<string> _injected = ["Hangfire.IJobCancellationToken", "Hangfire.Server.PerformContext", "System.Threading.CancellationToken", "Hangfire.Console.Server.PerformContext"];

    /// <summary>
    /// Reads the files into the context.
    /// </summary>
    public static void Read(IReadOnlyList<ImportFile> files, ImportContext context)
    {
        var jobs = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        foreach (var file in files.Where(f => !string.IsNullOrWhiteSpace(f.Content)))
        {
            if (ImportParsing.LooksLikeJson(file.Content))
                ReadJson(ImportParsing.Json(file.Content, file.Name), jobs);
            else
                ReadRows(ImportParsing.Csv(file.Content), jobs);
        }

        if (jobs.Count == 0)
            throw new ImportException("No Hangfire recurring job was found. Export the rows of the Hash table whose key starts with 'recurring-job:', or a JSON list of recurring jobs.");

        foreach (var (id, fields) in jobs)
            ReadJob(id, fields, context);

        context.Notes.Add(new ImportNote(ImportNoteLevel.Info,
            $"Hangfire jobs are .NET methods; their code cannot be imported. The jobs are created disabled on the worker '{context.Workers.Target}', and a C# stub per job type is in the download."));
    }

    private static void ReadRows(IEnumerable<Dictionary<string, string>> rows, Dictionary<string, Dictionary<string, string>> jobs)
    {
        foreach (var row in rows)
        {
            var key = row.GetValueOrDefault("Key") ?? row.GetValueOrDefault("key");
            var field = row.GetValueOrDefault("Field") ?? row.GetValueOrDefault("field");
            var value = row.GetValueOrDefault("Value") ?? row.GetValueOrDefault("value");

            if (key == null || field == null)
                continue;

            // Redis keys carry the prefix of the storage, "{hangfire}:recurring-job:id".
            var index = key.IndexOf(Prefix, StringComparison.Ordinal);

            if (index < 0)
                continue;

            var id = key[(index + Prefix.Length)..];

            if (!jobs.TryGetValue(id, out var fields))
                jobs[id] = fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            fields[field] = value;
        }
    }

    private static void ReadJson(JsonNode root, Dictionary<string, Dictionary<string, string>> jobs)
    {
        switch (root)
        {
            case JsonArray rows when rows.OfType<JsonObject>().Any(r => r.ContainsKey("Field") || r.ContainsKey("field")):
                ReadRows(rows.OfType<JsonObject>().Select(r => r.ToDictionary(p => p.Key, p => p.Value.Text() ?? p.Value?.ToJsonString(), StringComparer.OrdinalIgnoreCase)), jobs);
                break;

            case JsonArray list:
                foreach (var job in list.OfType<JsonObject>())
                {
                    var id = job.Text("Id") ?? job.Text("id") ?? job.Text("RecurringJobId");

                    if (id == null)
                        continue;

                    jobs[id] = Fields(job);
                }

                break;

            case JsonObject wrapper when wrapper["recurringJobs"] is JsonArray || wrapper["RecurringJobs"] is JsonArray:
                ReadJson(wrapper["recurringJobs"] ?? wrapper["RecurringJobs"], jobs);
                break;

            case JsonObject obj:
                foreach (var (key, value) in obj)
                {
                    var index = key.IndexOf(Prefix, StringComparison.Ordinal);

                    if (index >= 0 && value is JsonObject hash)
                        jobs[key[(index + Prefix.Length)..]] = Fields(hash);
                }

                break;
        }
    }

    private static Dictionary<string, string> Fields(JsonObject job)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (key, value) in job)
            fields[key] = value is JsonValue ? value.Text() : value?.ToJsonString();

        return fields;
    }

    private static void ReadJob(string id, Dictionary<string, string> fields, ImportContext context)
    {
        var item = context.Add(ImportItemKind.Job, id, id);
        var cron = CronConversion.FromUnix(fields.GetValueOrDefault("Cron"), allowSeconds: true, vixieDays: false);

        item.Notes.AddRange(cron.Notes);

        if (!cron.Ok)
            return;

        var (type, method, parameters, arguments) = Invocation(fields.GetValueOrDefault("Job"), item);

        if (type == null)
        {
            item.Notes.Add(new ImportNote(ImportNoteLevel.Unsupported, "The job's method could not be read from the 'Job' field."));
            return;
        }

        var shortType = type.Split(',')[0].Trim();
        var stubName = StubName(shortType, method, context);
        var visible = parameters.Where(p => !IsInjected(p.Type)).ToList();
        var data = new JsonObject();

        for (var i = 0; i < parameters.Count; i++)
        {
            if (IsInjected(parameters[i].Type))
                continue;

            data[ImportNames.Identifier(parameters[i].Name)] = i < arguments.Count ? arguments[i]?.DeepClone() : null;
        }

        context.Secrets.ScrubObject(data, $"the arguments of '{id}'", item.Key, [id]);

        if (data.Count > 0)
            item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "Hangfire does not store parameter names; the arguments are in the job data as Arg1, Arg2, …. Rename them in the stub and the job data."));

        if (!context.Stubs.Any(s => s.ClassName == stubName))
            context.Stubs.Add(new StubJob(stubName, shortType, method, [.. visible.Select(p => (ImportNames.Identifier(p.Name), StubGenerator.CSharpType(p.Type)))], $"Recurring job '{id}'."));

        var job = context.NewJob(id, id);

        job.Cron = cron.Cron;
        job.WorkerId = context.Workers.Target;
        job.JobName = stubName;
        job.JobData = data;
        job.Description = $"Imported from the Hangfire recurring job '{id}': {shortType}.{method}.";
        job.ConcurrencyPolicy = ConcurrentExecutionPolicy.Skip;

        var zone = fields.GetValueOrDefault("TimeZoneId");

        if (!string.IsNullOrWhiteSpace(zone))
        {
            job.TimeZoneId = CronConversion.NormalizeTimeZone(zone) ?? ScheduledJob.DefaultTimeZoneId;

            if (CronConversion.NormalizeTimeZone(zone) == null)
                item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The time zone '{zone}' is not known; the job runs in UTC."));
        }
        else
        {
            job.TimeZoneId = ScheduledJob.DefaultTimeZoneId;
        }

        if (fields.GetValueOrDefault("Queue") is { Length: > 0 } queue && queue != "default")
        {
            job.Tags.Add($"queue:{queue}");
            item.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"The job ran on the Hangfire queue '{queue}'; it is kept as a tag. Give the worker its own id if the queue separated workloads."));
        }

        if (fields.GetValueOrDefault("Error") is { Length: > 0 })
            item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "Hangfire recorded an error for this recurring job."));

        if (context.WorkerOffers(job.WorkerId, stubName))
        {
            item.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"The worker '{job.WorkerId}' already offers {stubName}."));
        }
        else
        {
            item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"Needs a worker: port {shortType}.{method} into the job {stubName} (stubs/{stubName}.cs) on the worker '{job.WorkerId}', then enable the job."));
        }

        item.Job = job;
        item.Summary = $"{shortType}.{method} · {fields.GetValueOrDefault("Cron")}{(job.TimeZoneId != ScheduledJob.DefaultTimeZoneId ? $" ({job.TimeZoneId})" : string.Empty)}";
    }

    private static bool IsInjected(string type) => _injected.Contains((type ?? string.Empty).Split(',')[0].Trim());

    /// <summary>
    /// The job type of a ported job: the class name, with the method when it is not Execute or Run, ending in "Job".
    /// Two types with the same class name get their namespace in the name.
    /// </summary>
    internal static string StubName(string type, string method, ImportContext context)
    {
        var simple = ImportNames.Identifier(type.Split('.', '+')[^1]);
        var name = method is null or "Execute" or "ExecuteAsync" or "Run" or "RunAsync" ? simple : simple + ImportNames.Identifier(method);

        if (!name.EndsWith("Job", StringComparison.Ordinal))
            name += "Job";

        if (context.Stubs.Any(s => s.ClassName == name && (s.OriginalType != type || s.Method != method)))
            name = ImportNames.Identifier(type) + (method is null ? string.Empty : ImportNames.Identifier(method)) + "Job";

        return name;
    }

    /// <summary>
    /// The type, method, parameters and arguments of Hangfire's serialized invocation. Hangfire writes it as
    /// <c>{"Type": …, "Method": …, "ParameterTypes": "[…]", "Arguments": "[…]"}</c>, where the two lists are JSON text and each
    /// argument is JSON text again. Newer versions use the short names <c>t, m, p, a</c>.
    /// </summary>
    private static (string Type, string Method, List<(string Name, string Type)> Parameters, List<JsonNode> Arguments) Invocation(string json, ImportPlanItem item)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (null, null, [], []);

        JsonObject job;

        try
        {
            job = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = ImportLimits.MaxDepth }) as JsonObject;
        }
        catch (JsonException)
        {
            return (null, null, [], []);
        }

        if (job == null)
            return (null, null, [], []);

        var type = job.Text("Type") ?? job.Text("t");
        var method = job.Text("Method") ?? job.Text("m");
        var parameterTypes = List(job["ParameterTypes"] ?? job["p"]).Select(p => p.Text() ?? string.Empty).ToList();
        var arguments = List(job["Arguments"] ?? job["a"]).Select(a =>
        {
            // Each argument is JSON in a string.
            if (a.Text() is { } text)
            {
                try
                {
                    return JsonNode.Parse(text);
                }
                catch (JsonException)
                {
                    return JsonValue.Create(text);
                }
            }

            return a?.DeepClone();
        }).ToList();

        if (parameterTypes.Count == 0 && arguments.Count > 0)
            parameterTypes = [.. arguments.Select(_ => string.Empty)];

        var parameters = parameterTypes.Select((t, i) => ($"arg{i + 1}", t)).ToList();


        return (type, method, parameters, arguments);
    }

    private static IEnumerable<JsonNode> List(JsonNode node)
    {
        if (node is JsonArray array)
            return array;

        if (node.Text() is { Length: > 0 } text)
        {
            try
            {
                return JsonNode.Parse(text) as JsonArray ?? [];
            }
            catch (JsonException)
            {
                return [];
            }
        }

        return [];
    }
}
