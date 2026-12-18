namespace Fulow.Application.Importing;

/// <summary>
/// What the planner knows about the project it imports into. Filled from the database and the worker store by the
/// handler, or by hand in tests, so that planning itself touches nothing.
/// </summary>
public sealed class ImportEnvironment
{
    /// <summary>Registered workers: id, whether active, job types.</summary>
    public List<ImportWorkerInfo> Workers { get; set; } = [];

    /// <summary>Names of the enabled AI connections of the project, with their provider.</summary>
    public List<(string Name, string Provider)> AiConnections { get; set; } = [];

    /// <summary>Connections of connectors in the project: connector key and connection name.</summary>
    public List<(string ConnectorKey, string Name)> ConnectorConnections { get; set; } = [];

    /// <summary>Keys of connectors imported into the project from OpenAPI documents.</summary>
    public HashSet<string> ProjectConnectors { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Names of the secrets of the project.</summary>
    public HashSet<string> SecretNames { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Items earlier imports created in the project, by source, kind and original id.</summary>
    public List<ImportedItemInfo> Imported { get; set; } = [];
}

/// <summary>
/// A registered worker.
/// </summary>
public sealed record ImportWorkerInfo(string WorkerId, bool IsActive, IReadOnlyCollection<string> JobNames);

/// <summary>
/// An item an earlier import created, whether the job or workflow still exists, and whether it was changed in Fulow
/// since.
/// </summary>
public sealed record ImportedItemInfo(string Source, string Kind, string OriginalId, Guid EntityId, string ContentHash, bool EntityExists, bool ChangedSince = false);

/// <summary>
/// The state of one planning run, shared by the reader of a source and the planner.
/// </summary>
public sealed class ImportContext
{
    /// <summary>Creates a context.</summary>
    public ImportContext(ImportSource source, ImportOptions options, ImportEnvironment environment)
    {
        Source = source;
        Options = options ?? new ImportOptions();
        Environment = environment ?? new ImportEnvironment();
        Secrets = new ImportSecrets(ImportNames.SourceName(source));
        DefaultTimeZone = CronConversion.NormalizeTimeZone(Options.TimeZoneId) ?? ScheduledJob.DefaultTimeZoneId;
        Workers = new ImportWorkers
        {
            Http = PickWorker(Options.HttpWorkerId, CommandMapping.HttpJobName),
            Command = PickWorker(Options.CommandWorkerId, CommandMapping.CommandJobName),
            Sql = PickWorker(Options.SqlWorkerId, CommandMapping.SqlJobName),
            Email = PickWorker(null, CommandMapping.EmailJobName),
            Script = PickWorker(null, CommandMapping.ScriptJobName),
            Target = string.IsNullOrWhiteSpace(Options.TargetWorkerId) ? $"{ImportNames.SourceName(source)}-worker" : Options.TargetWorkerId.Trim(),
        };

        if (!string.IsNullOrWhiteSpace(Options.TimeZoneId) && CronConversion.NormalizeTimeZone(Options.TimeZoneId) == null)
            Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The time zone '{Options.TimeZoneId}' is not known; UTC is used."));
    }

    /// <summary>Source tool.</summary>
    public ImportSource Source { get; }

    /// <summary>Lower case source name.</summary>
    public string SourceName => ImportNames.SourceName(Source);

    /// <summary>Options.</summary>
    public ImportOptions Options { get; }

    /// <summary>The project.</summary>
    public ImportEnvironment Environment { get; }

    /// <summary>Credentials found so far.</summary>
    public ImportSecrets Secrets { get; }

    /// <summary>Workers jobs are mapped to.</summary>
    public ImportWorkers Workers { get; }

    /// <summary>Time zone of schedules without one.</summary>
    public string DefaultTimeZone { get; }

    /// <summary>Planned items.</summary>
    public List<ImportPlanItem> Items { get; } = [];

    /// <summary>Notes on the whole import.</summary>
    public List<ImportNote> Notes { get; } = [];

    /// <summary>Commands to add to the Command worker.</summary>
    public List<CommandJob> Commands { get; } = [];

    /// <summary>SQL connections to add to the SQL worker: name and a connection string with the password replaced.</summary>
    public Dictionary<string, (string Provider, string ConnectionString)> SqlConnections { get; } = new(StringComparer.Ordinal);

    /// <summary>Job types to write stubs for.</summary>
    public List<StubJob> Stubs { get; } = [];

    /// <summary>
    /// Adds an item and returns it.
    /// </summary>
    public ImportPlanItem Add(ImportItemKind kind, string originalId, string name)
    {
        if (Items.Count >= ImportLimits.MaxItems)
            throw ImportMessages.Error(ImportMessages.TooManyItems, ImportLimits.MaxItems);

        var item = new ImportPlanItem
        {
            Kind = kind,
            OriginalId = originalId,
            Key = ImportNames.ItemKey(kind, originalId),
            Name = ImportNames.DisplayName(name),
        };

        // Two items with the same id (a file uploaded twice) would be imported over each other.
        if (Items.Any(i => i.Key == item.Key))
        {
            item.OriginalId = $"{originalId}#{Items.Count(i => i.OriginalId.StartsWith(originalId, StringComparison.Ordinal)) + 1}";
            item.Key = ImportNames.ItemKey(kind, item.OriginalId);
            item.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"Another item has the id '{originalId}'; this one is imported as '{item.OriginalId}'."));
        }

        Items.Add(item);

        return item;
    }

    /// <summary>
    /// A new job spec with the tags every imported job gets.
    /// </summary>
    public ImportJobSpec NewJob(string originalId, string name) => new()
    {
        Ref = originalId,
        OriginalId = originalId,
        DisplayName = ImportNames.DisplayName(name),
        Tags = [$"imported:{SourceName}"],
        TimeZoneId = DefaultTimeZone,
        IsActive = true,
    };

    /// <summary>
    /// Whether a worker that offers <paramref name="jobName"/> is registered under <paramref name="workerId"/>.
    /// </summary>
    public bool WorkerOffers(string workerId, string jobName)
        => Environment.Workers.Any(w => string.Equals(w.WorkerId, workerId, StringComparison.Ordinal) && w.JobNames.Contains(jobName));

    private string PickWorker(string chosen, string jobName)
    {
        if (!string.IsNullOrWhiteSpace(chosen))
            return chosen.Trim();

        return Environment.Workers.Where(w => w.JobNames.Contains(jobName)).OrderByDescending(w => w.IsActive).ThenBy(w => w.WorkerId, StringComparer.Ordinal).FirstOrDefault()?.WorkerId;
    }
}

/// <summary>
/// A job type of a ported scheduler for which a C# stub is generated.
/// </summary>
/// <param name="ClassName">Name of the job class, and the job type on the worker.</param>
/// <param name="OriginalType">The type in the source.</param>
/// <param name="Method">The method the source called.</param>
/// <param name="Parameters">Parameter names and .NET types.</param>
/// <param name="Description">What the job was.</param>
public sealed record StubJob(string ClassName, string OriginalType, string Method, IReadOnlyList<(string Name, string Type)> Parameters, string Description);
