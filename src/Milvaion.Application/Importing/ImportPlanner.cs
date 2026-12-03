using Milvaion.Application.Importing.Sources;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Importing;

/// <summary>
/// Plans an import: reads the source, maps it to jobs and workflows, and works out what apply would create, update or
/// skip. Planning reads nothing but the files and the <see cref="ImportEnvironment"/>, and changes nothing.
/// </summary>
public static partial class ImportPlanner
{
    /// <summary>
    /// The plan of an import.
    /// </summary>
    /// <exception cref="ImportException">The files cannot be read as the source.</exception>
    public static ImportPlan Plan(ImportSource source, IReadOnlyList<ImportFile> files, ImportOptions options, ImportEnvironment environment)
    {
        ImportLimits.Check(files);

        var context = new ImportContext(source, options, environment);

        switch (source)
        {
            case ImportSource.N8n:
                N8nImporter.Read(files, context);
                break;
            case ImportSource.Kestra:
                KestraImporter.Read(files, context);
                break;
            case ImportSource.Crontab:
                CrontabImporter.Read(files, context);
                break;
            case ImportSource.Kubernetes:
                KubernetesImporter.Read(files, context);
                break;
            case ImportSource.Hangfire:
                HangfireImporter.Read(files, context);
                break;
            case ImportSource.Quartz:
                QuartzImporter.Read(files, context);
                break;
            case ImportSource.Temporal:
                TemporalImporter.Read(files, context);
                break;
            default:
                throw new ImportException($"'{source}' is not a source Milvaion imports from.");
        }

        if (context.Items.Count == 0)
            throw new ImportException("Nothing to import was found in the files.");

        return Finish(context);
    }

    private static ImportPlan Finish(ImportContext context)
    {
        var plan = new ImportPlan
        {
            Source = context.Source,
            Workers = context.Workers,
            Notes = [.. context.Notes],
        };

        context.Secrets.MarkExisting(context.Environment.SecretNames);

        var secrets = context.Secrets.Required.Where(s => s.Items.Count > 0).ToList();

        foreach (var item in context.Items)
        {
            if (item.Job == null && item.Workflow == null)
            {
                item.Status = ImportItemStatus.Unsupported;
                item.Action = ImportAction.None;

                if (!item.Notes.Any(n => n.Level == ImportNoteLevel.Unsupported))
                    item.Notes.Add(new ImportNote(ImportNoteLevel.Unsupported, "It cannot be imported."));

                plan.Items.Add(item);
                continue;
            }

            foreach (var missing in secrets.Where(s => !s.Exists && s.Items.Contains(item.Key)))
                item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"Create the secret '{missing.Name}' ({missing.FoundIn}) in the project, then enable it."));

            var attention = item.Notes.Any(n => n.Level != ImportNoteLevel.Info)
                            || item.Workflow != null && ImportWorkflows.NeedsAttention(item.Workflow);

            item.Status = attention ? ImportItemStatus.NeedsAttention : ImportItemStatus.Converted;

            if (attention)
            {
                if (item.Job != null)
                    item.Job.IsActive = false;

                if (item.Workflow != null)
                    item.Workflow.IsActive = false;
            }

            item.ContentHash = ImportNames.Hash(new { item.Name, item.Job, item.Workflow });

            var earlier = context.Environment.Imported.FirstOrDefault(i => i.Source == context.SourceName && i.Kind == item.Kind.ToString() && i.OriginalId == item.OriginalId);

            if (earlier is { EntityExists: true })
            {
                item.ExistingId = earlier.EntityId;
                item.Action = earlier.ContentHash == item.ContentHash || earlier.ChangedSince ? ImportAction.Skip : ImportAction.Update;

                if (earlier.ChangedSince && earlier.ContentHash != item.ContentHash)
                    item.Notes.Add(new ImportNote(ImportNoteLevel.Info, "It was changed in Milvaion after the last import, so the import leaves it as it is. Delete it to import it again."));
            }
            else
            {
                item.Action = ImportAction.Create;
            }

            plan.Items.Add(item);
        }

        plan.Secrets = secrets;
        plan.Files = Files(context);
        plan.Summary = Summarize(plan.Items);

        return plan;
    }

    /// <summary>
    /// Counts of items.
    /// </summary>
    public static ImportPlanSummary Summarize(IEnumerable<ImportPlanItem> items)
    {
        var list = items.ToList();

        return new ImportPlanSummary
        {
            Converted = list.Count(i => i.Status == ImportItemStatus.Converted),
            NeedsAttention = list.Count(i => i.Status == ImportItemStatus.NeedsAttention),
            Unsupported = list.Count(i => i.Status == ImportItemStatus.Unsupported),
            Updates = list.Count(i => i.Action == ImportAction.Update),
            Unchanged = list.Count(i => i.Action == ImportAction.Skip),
        };
    }

    private static List<ImportGeneratedFile> Files(ImportContext context)
    {
        var files = new List<ImportGeneratedFile>();

        if (context.Commands.Count > 0)
        {
            files.Add(new ImportGeneratedFile("commands.json",
                $"Commands to add to the Command worker{(context.Workers.Command != null ? $" '{context.Workers.Command}'" : string.Empty)} (appsettings.json, CommandWorker:Commands)",
                CommandMapping.ConfigurationFile(context.Commands)));
        }

        if (context.SqlConnections.Count > 0)
        {
            var connections = new JsonObject();

            foreach (var (name, (provider, connectionString)) in context.SqlConnections)
                connections[name] = new JsonObject { ["ConnectionString"] = connectionString, ["Provider"] = provider };

            files.Add(new ImportGeneratedFile("sql-connections.json",
                "Connections to add to the SQL worker (appsettings.json, SqlExecutorConfig:Connections). Put the passwords in; the import never copies them.",
                new JsonObject { ["SqlExecutorConfig"] = new JsonObject { ["Connections"] = connections } }.ToJsonString(ImportNames.Json)));
        }

        files.AddRange(StubGenerator.Generate(context.Stubs, context.Workers.Target, context.Source.ToString()));

        return files;
    }

    /// <summary>
    /// The plan as JSON, the way the API returns it. Used for golden files.
    /// </summary>
    public static string ToJson(ImportPlan plan) => JsonSerializer.Serialize(plan, ImportNames.Json);

    /// <summary>
    /// Replaces the hashes and generated ids in a plan's JSON, so plans can be compared across runs.
    /// </summary>
    public static string Normalize(string json) => Hash().Replace(json, "\"contentHash\": \"<hash>\"");

    [GeneratedRegex("\"contentHash\": \"[0-9a-f]{64}\"")]
    private static partial Regex Hash();
}
