using System.Text.Json.Nodes;

namespace Milvaion.Application.Importing.Sources;

/// <summary>
/// Reads Kubernetes CronJob manifests: YAML with one or many documents, or the JSON of <c>kubectl get cronjobs -o json</c>.
/// </summary>
public static class KubernetesImporter
{
    /// <summary>
    /// Reads the files into the context.
    /// </summary>
    public static void Read(IReadOnlyList<ImportFile> files, ImportContext context)
    {
        var others = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var file in files.Where(f => !string.IsNullOrWhiteSpace(f.Content)))
        {
            var documents = ImportParsing.LooksLikeJson(file.Content) ? [ImportParsing.Json(file.Content, file.Name)] : ImportParsing.YamlDocuments(file.Content, file.Name);

            foreach (var document in documents.SelectMany(Flatten))
            {
                var kind = document.Text("kind");

                if (kind == "CronJob")
                    ReadCronJob(document, context);
                else
                    others[kind ?? "(no kind)"] = others.GetValueOrDefault(kind ?? "(no kind)") + 1;
            }
        }

        if (others.Count > 0)
            context.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"Left out, as they are not CronJobs: {string.Join(", ", others.Select(o => $"{o.Value} {o.Key}"))}."));
    }

    private static IEnumerable<JsonObject> Flatten(JsonNode document)
    {
        if (document is JsonObject obj && obj.Text("kind") is "List" or "CronJobList" && obj["items"] is JsonArray items)
            return items.OfType<JsonObject>();

        return document is JsonObject single ? [single] : [];
    }

    private static void ReadCronJob(JsonObject cronJob, ImportContext context)
    {
        var name = cronJob["metadata"].Text("name") ?? "cronjob";
        var ns = cronJob["metadata"].Text("namespace") ?? "default";
        var item = context.Add(ImportItemKind.Job, $"{ns}/{name}", name);
        var spec = cronJob["spec"] as JsonObject ?? [];
        var cron = CronConversion.FromUnix(spec.Text("schedule"));

        item.Notes.AddRange(cron.Notes);

        if (!cron.Ok)
            return;

        var job = context.NewJob(item.OriginalId, name);

        job.Cron = cron.Cron;
        job.Description = $"Imported from the Kubernetes CronJob {ns}/{name}.";
        job.Tags.Add($"namespace:{ns}");

        var zone = spec.Text("timeZone");

        if (zone != null)
        {
            job.TimeZoneId = CronConversion.NormalizeTimeZone(zone) ?? job.TimeZoneId;

            if (CronConversion.NormalizeTimeZone(zone) == null)
                item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The time zone '{zone}' is not known; the job runs in {job.TimeZoneId}."));
        }
        else if (cron.TimeZoneId != null)
        {
            job.TimeZoneId = cron.TimeZoneId;
        }
        else
        {
            job.TimeZoneId = ScheduledJob.DefaultTimeZoneId;
            item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The CronJob had no time zone, so it ran in the controller's zone, usually UTC. The job runs in UTC."));
        }

        switch (spec.Text("concurrencyPolicy") ?? "Allow")
        {
            case "Forbid":
                job.ConcurrencyPolicy = ConcurrentExecutionPolicy.Skip;
                break;
            case "Replace":
                job.ConcurrencyPolicy = ConcurrentExecutionPolicy.Skip;
                item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, "concurrencyPolicy Replace stopped the running job for the new one. Milvaion skips the new run instead; cancel long runs with a timeout."));
                break;
            default:
                job.ConcurrencyPolicy = ConcurrentExecutionPolicy.Queue;
                item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "concurrencyPolicy Allow let runs overlap. Milvaion queues a run while another is active."));
                break;
        }

        if (spec.Bool("suspend"))
        {
            job.IsActive = false;
            item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The CronJob was suspended, so the job is created disabled."));
        }

        if (spec.Long("startingDeadlineSeconds") is { } deadline)
        {
            job.MissedRunPolicy = MissedRunPolicy.RunOnce;
            item.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"startingDeadlineSeconds ({deadline}) is not imported: a run missed while Milvaion was down runs once when it is back."));
        }

        var jobSpec = spec["jobTemplate"]?["spec"] as JsonObject ?? [];

        if (jobSpec.Long("activeDeadlineSeconds") is { } active && active > 0)
            job.ExecutionTimeoutSeconds = (int)Math.Min(active, int.MaxValue);

        if (jobSpec.Long("backoffLimit") is { } backoff)
            item.Notes.Add(new ImportNote(ImportNoteLevel.Info, $"backoffLimit ({backoff}) is not imported; the worker's retry settings apply."));

        var podSpec = jobSpec["template"]?["spec"] as JsonObject ?? [];
        var containers = (podSpec["containers"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];

        if (containers.Count == 0)
        {
            item.Notes.Add(new ImportNote(ImportNoteLevel.Unsupported, "The CronJob has no container."));
            return;
        }

        if (containers.Count > 1)
            item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The pod had {containers.Count} containers; only '{containers[0].Text("name")}' is imported."));

        foreach (var (key, what) in new[] { ("initContainers", "init containers"), ("volumes", "volumes") })
        {
            if (podSpec[key] is JsonArray { Count: > 0 })
                item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The pod had {what}, which the Command worker does not have. Provide what they did on the worker's machine."));
        }

        var container = containers[0];
        var image = container.Text("image") ?? "(no image)";
        var argv = new List<string>();

        argv.AddRange((container["command"] as JsonArray ?? []).Select(a => a.Text() ?? string.Empty));
        argv.AddRange((container["args"] as JsonArray ?? []).Select(a => a.Text() ?? string.Empty));

        var environment = Environment(container, item, context);
        string[] nameParts = [ns, name];

        if (argv.Count == 0)
        {
            item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The container ran the entrypoint of the image '{image}', which the import cannot see. Set the program in commands.json."));
            argv.Add("TODO-entrypoint-of-" + CommandMapping.CommandName(image));
        }

        var isShell = argv.Count >= 3 && Path.GetFileName(argv[0]) is "sh" or "bash" or "ash" or "dash" && argv[1] is "-c" or "-ec" or "-ce" or "-lc";

        if (isShell)
        {
            CrontabImporter.MapCommand(string.Join(' ', argv.Skip(2)), environment, job, item, context, nameParts, $"From the Kubernetes CronJob {ns}/{name} (image {image}).");
        }
        else if (Path.GetFileName(argv[0]) is "curl" or "wget" && CommandMapping.TryHttp(string.Join(' ', argv.Select(Quote)), context.Secrets, item.Key, nameParts, item.Notes) is { } http)
        {
            job.WorkerId = context.Workers.Http ?? "http-worker";
            job.JobName = CommandMapping.HttpJobName;
            job.JobData = http;
            item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "The container only called an address, so it runs on the HTTP worker."));
        }
        else
        {
            var commandName = CommandMapping.CommandName(context.SourceName, ns, name);
            var mapped = CommandMapping.Exec(commandName, argv, environment, container.Text("workingDir"), $"From the Kubernetes CronJob {ns}/{name} (image {image}).",
                                             context.Secrets, item.Key, nameParts);

            context.Commands.Add(mapped);
            job.WorkerId = context.Workers.Command ?? "command-worker";
            job.JobName = CommandMapping.CommandJobName;
            job.JobData = mapped.JobData;

            item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The Command worker runs only the commands in its configuration. Add '{commandName}' from commands.json to it, then enable the job."));
        }

        if (job.JobName == CommandMapping.CommandJobName)
            item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The command ran in the image '{image}'. The Command worker runs it on its own machine: build the worker's image with what the command needs."));

        item.Job = job;
        item.Summary = $"{(job.JobName == CommandMapping.HttpJobName ? "HTTP" : "Command")} · {spec.Text("schedule")}{(job.TimeZoneId != ScheduledJob.DefaultTimeZoneId ? $" ({job.TimeZoneId})" : string.Empty)}";
    }

    private static Dictionary<string, string> Environment(JsonObject container, ImportPlanItem item, ImportContext context)
    {
        var environment = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var variable in (container["env"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var name = variable.Text("name");

            if (string.IsNullOrWhiteSpace(name))
                continue;

            if (variable["valueFrom"] is JsonObject from)
            {
                if (from["secretKeyRef"] is JsonObject secret)
                {
                    environment[name] = context.Secrets.Named($"{secret.Text("name")}-{secret.Text("key")}", $"the Kubernetes secret {secret.Text("name")}, key {secret.Text("key")} ({name})", item.Key);
                }
                else if (from["configMapKeyRef"] is JsonObject map)
                {
                    environment[name] = string.Empty;
                    item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"{name} came from the ConfigMap {map.Text("name")} ({map.Text("key")}). Set its value in commands.json."));
                }
                else
                {
                    item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"{name} came from the pod itself (fieldRef or resourceFieldRef), which a worker does not have. It is left out."));
                }

                continue;
            }

            environment[name] = variable.Text("value") ?? string.Empty;
        }

        foreach (var source in (container["envFrom"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var what = source["secretRef"] is JsonObject s ? $"the secret {s.Text("name")}" : source["configMapRef"] is JsonObject c ? $"the ConfigMap {c.Text("name")}" : "another source";
            item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"Environment variables came from {what} (envFrom). Add them to the command's environment; put secret values into project secrets."));
        }

        return environment;
    }

    private static string Quote(string argument) => argument.Contains(' ') || argument.Contains('\'') || argument.Length == 0 ? "'" + argument.Replace("'", "'\\''") + "'" : argument;
}
