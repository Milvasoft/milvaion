using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Fulow.Application.Importing;

/// <summary>
/// The tools Fulow imports jobs and workflows from.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ImportSource
{
    /// <summary>n8n workflow JSON export.</summary>
    N8n,

    /// <summary>Kestra flow YAML.</summary>
    Kestra,

    /// <summary>A crontab file.</summary>
    Crontab,

    /// <summary>Kubernetes CronJob manifests.</summary>
    Kubernetes,

    /// <summary>Hangfire recurring jobs from a storage export.</summary>
    Hangfire,

    /// <summary>Quartz.NET job scheduling data or QRTZ_* table exports.</summary>
    Quartz,

    /// <summary>Temporal schedules.</summary>
    Temporal,
}

/// <summary>
/// What the plan says about one item.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ImportItemStatus
{
    /// <summary>Created as it is.</summary>
    Converted,

    /// <summary>Created disabled, with what is left to finish.</summary>
    NeedsAttention,

    /// <summary>Not created.</summary>
    Unsupported,
}

/// <summary>
/// Kind of a planned item.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ImportItemKind
{
    /// <summary>A scheduled job.</summary>
    Job,

    /// <summary>A workflow.</summary>
    Workflow,
}

/// <summary>
/// What apply does with a planned item.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ImportAction
{
    /// <summary>Nothing: the item is unsupported.</summary>
    None,

    /// <summary>Creates it.</summary>
    Create,

    /// <summary>Updates the item an earlier import created.</summary>
    Update,

    /// <summary>An earlier import created the same thing: nothing changes.</summary>
    Skip,
}

/// <summary>
/// Severity of a note.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ImportNoteLevel
{
    /// <summary>Good to know; nothing to do.</summary>
    Info,

    /// <summary>Something to finish after the import.</summary>
    Attention,

    /// <summary>What could not be imported.</summary>
    Unsupported,
}

/// <summary>
/// One uploaded or pasted file.
/// </summary>
public sealed class ImportFile
{
    /// <summary>File name, used to tell files apart and to recognise QRTZ table exports.</summary>
    public string Name { get; set; }

    /// <summary>Text of the file.</summary>
    public string Content { get; set; }
}

/// <summary>
/// Choices that shape the plan.
/// </summary>
public sealed class ImportOptions
{
    /// <summary>Worker that runs HTTP requests. Default: the first active worker that offers HttpRequestSenderJob.</summary>
    public string HttpWorkerId { get; set; }

    /// <summary>Worker that runs commands. Default: the first active worker that offers CommandExecutionJob.</summary>
    public string CommandWorkerId { get; set; }

    /// <summary>Worker that runs SQL. Default: the first active worker that offers SqlExecutionJob.</summary>
    public string SqlWorkerId { get; set; }

    /// <summary>Worker that will run ported Hangfire, Quartz and Temporal jobs. Default: hangfire-worker, quartz-worker or temporal-worker.</summary>
    public string TargetWorkerId { get; set; }

    /// <summary>Time zone of schedules that name none (crontab). Default UTC.</summary>
    public string TimeZoneId { get; set; }

    /// <summary>crontab only: <c>auto</c> (default), <c>user</c> (five time fields and the command) or <c>system</c> (a user name after the time fields).</summary>
    public string CrontabFormat { get; set; }
}

/// <summary>
/// A note on an item or a step.
/// </summary>
public sealed record ImportNote(ImportNoteLevel Level, string Message, string Path = null);

/// <summary>
/// A secret the imported items refer to and that has to exist in the project.
/// </summary>
public sealed class ImportSecretRequirement
{
    /// <summary>Name to create the secret under.</summary>
    public string Name { get; set; }

    /// <summary>Where the value was found, without the value.</summary>
    public string FoundIn { get; set; }

    /// <summary>Keys of the items that refer to it.</summary>
    public List<string> Items { get; set; } = [];

    /// <summary>Whether the project already has a secret of that name.</summary>
    public bool Exists { get; set; }
}

/// <summary>
/// A file the plan can generate: job stubs, command and SQL worker configuration.
/// </summary>
public sealed record ImportGeneratedFile(string Path, string Description, [property: JsonIgnore] string Content);

/// <summary>
/// The workers the plan maps jobs to.
/// </summary>
public sealed class ImportWorkers
{
    /// <summary>Worker of HTTP jobs, or null when none is registered.</summary>
    public string Http { get; set; }

    /// <summary>Worker of command jobs, or null when none is registered.</summary>
    public string Command { get; set; }

    /// <summary>Worker of SQL jobs, or null when none is registered.</summary>
    public string Sql { get; set; }

    /// <summary>Worker of e-mail jobs, or null when none is registered.</summary>
    public string Email { get; set; }

    /// <summary>Worker of scripts, or null when none is registered.</summary>
    public string Script { get; set; }

    /// <summary>Worker of ported jobs.</summary>
    public string Target { get; set; }
}

/// <summary>
/// The dry run of an import.
/// </summary>
public sealed class ImportPlan
{
    /// <summary>Source tool.</summary>
    public ImportSource Source { get; set; }

    /// <summary>Planned items, in the order of the source.</summary>
    public List<ImportPlanItem> Items { get; set; } = [];

    /// <summary>Secrets the items refer to.</summary>
    public List<ImportSecretRequirement> Secrets { get; set; } = [];

    /// <summary>Notes about the whole source.</summary>
    public List<ImportNote> Notes { get; set; } = [];

    /// <summary>Files the plan generates (download them from the stubs endpoint).</summary>
    public List<ImportGeneratedFile> Files { get; set; } = [];

    /// <summary>Workers the jobs are mapped to.</summary>
    public ImportWorkers Workers { get; set; } = new();

    /// <summary>Counts by status.</summary>
    public ImportPlanSummary Summary { get; set; } = new();
}

/// <summary>
/// Counts of a plan.
/// </summary>
public sealed class ImportPlanSummary
{
    /// <summary>Items created as they are.</summary>
    public int Converted { get; set; }

    /// <summary>Items created disabled.</summary>
    public int NeedsAttention { get; set; }

    /// <summary>Items not created.</summary>
    public int Unsupported { get; set; }

    /// <summary>Items an earlier import created and that change.</summary>
    public int Updates { get; set; }

    /// <summary>Items an earlier import created and that do not change.</summary>
    public int Unchanged { get; set; }
}

/// <summary>
/// One item of a plan: a job or a workflow.
/// </summary>
public sealed class ImportPlanItem
{
    /// <summary>Key to select the item for apply: kind and original id.</summary>
    public string Key { get; set; }

    /// <summary>Job or workflow.</summary>
    public ImportItemKind Kind { get; set; }

    /// <summary>Id in the source tool.</summary>
    public string OriginalId { get; set; }

    /// <summary>Name it gets in Fulow.</summary>
    public string Name { get; set; }

    /// <summary>Converted, needs attention or unsupported.</summary>
    public ImportItemStatus Status { get; set; }

    /// <summary>What apply does with it.</summary>
    public ImportAction Action { get; set; }

    /// <summary>Id of the job or workflow an earlier import created.</summary>
    public Guid? ExistingId { get; set; }

    /// <summary>One line on what it does.</summary>
    public string Summary { get; set; }

    /// <summary>What to know and what to finish.</summary>
    public List<ImportNote> Notes { get; set; } = [];

    /// <summary>The job it creates.</summary>
    public ImportJobSpec Job { get; set; }

    /// <summary>The workflow it creates.</summary>
    public ImportWorkflowSpec Workflow { get; set; }

    /// <summary>Hash of what apply creates. Equal hashes mean nothing changes.</summary>
    public string ContentHash { get; set; }

    /// <summary>Keys of items of the same import this one needs, for example a workflow it runs as a sub-workflow. Apply creates them too.</summary>
    public List<string> DependsOn { get; set; } = [];
}

/// <summary>
/// A job to create.
/// </summary>
public sealed class ImportJobSpec
{
    /// <summary>Key within the plan, used by workflow steps.</summary>
    public string Ref { get; set; }

    /// <summary>Id in the source tool.</summary>
    public string OriginalId { get; set; }

    /// <summary>Display name.</summary>
    public string DisplayName { get; set; }

    /// <summary>Description.</summary>
    public string Description { get; set; }

    /// <summary>Tags.</summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>Worker id.</summary>
    public string WorkerId { get; set; }

    /// <summary>Job type on the worker.</summary>
    public string JobName { get; set; }

    /// <summary>Job data.</summary>
    public JsonNode JobData { get; set; }

    /// <summary>Six part cron, or null for a job that only runs as a workflow step or once.</summary>
    public string Cron { get; set; }

    /// <summary>IANA time zone of the cron.</summary>
    public string TimeZoneId { get; set; } = ScheduledJob.DefaultTimeZoneId;

    /// <summary>Only runs as a step of a workflow of the import.</summary>
    public bool StepOnly { get; set; }

    /// <summary>One-time run (UTC), when the source had one.</summary>
    public DateTime? ExecuteAt { get; set; }

    /// <summary>Whether the job is on after the import.</summary>
    public bool IsActive { get; set; }

    /// <summary>Skip or Queue.</summary>
    public ConcurrentExecutionPolicy ConcurrencyPolicy { get; set; } = ConcurrentExecutionPolicy.Skip;

    /// <summary>Time limit of a run.</summary>
    public int? ExecutionTimeoutSeconds { get; set; }

    /// <summary>What happens to runs missed while the scheduler was down.</summary>
    public MissedRunPolicy MissedRunPolicy { get; set; } = MissedRunPolicy.RunOnce;
}

/// <summary>
/// A workflow to create.
/// </summary>
public sealed class ImportWorkflowSpec
{
    /// <summary>Id in the source tool.</summary>
    public string OriginalId { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>Description.</summary>
    public string Description { get; set; }

    /// <summary>Tags.</summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>Six part cron of the workflow, or null.</summary>
    public string Cron { get; set; }

    /// <summary>IANA time zone of the cron.</summary>
    public string TimeZoneId { get; set; } = ScheduledJob.DefaultTimeZoneId;

    /// <summary>Input of scheduled runs.</summary>
    public JsonNode ScheduleInput { get; set; }

    /// <summary>JSON Schema of the run input.</summary>
    public JsonObject InputSchema { get; set; }

    /// <summary>Whether the workflow is on after the import.</summary>
    public bool IsActive { get; set; }

    /// <summary>What a run that is due while one is active does.</summary>
    public WorkflowOverlapPolicy OverlapPolicy { get; set; }

    /// <summary>Canvas notes: <c>{ text, x, y, width, height }</c>.</summary>
    public JsonArray Notes { get; set; }

    /// <summary>Steps.</summary>
    public List<ImportStepSpec> Steps { get; set; } = [];

    /// <summary>Edges.</summary>
    public List<ImportEdgeSpec> Edges { get; set; } = [];

    /// <summary>Webhook and event triggers.</summary>
    public List<ImportTriggerSpec> Triggers { get; set; } = [];

    /// <summary>Jobs the Task steps run. Created with the workflow.</summary>
    public List<ImportJobSpec> Jobs { get; set; } = [];

    /// <summary>Workflows the ForEach steps run for every item. Created with the workflow.</summary>
    public List<ImportWorkflowSpec> Children { get; set; } = [];
}

/// <summary>
/// A step of a workflow to create.
/// </summary>
public sealed class ImportStepSpec
{
    /// <summary>Step key.</summary>
    public string Key { get; set; }

    /// <summary>Label.</summary>
    public string Name { get; set; }

    /// <summary>Node type.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public WorkflowNodeType NodeType { get; set; }

    /// <summary>Ref of the job of a Task step.</summary>
    public string JobRef { get; set; }

    /// <summary>Configuration. A <c>workflowRef</c> names a workflow of the import by its original id, and becomes <c>workflowId</c> on apply.</summary>
    public JsonObject Config { get; set; }

    /// <summary>Input.</summary>
    public JsonNode Input { get; set; }

    /// <summary>Retry policy.</summary>
    public WorkflowStepPolicy Policy { get; set; }

    /// <summary>Canvas position.</summary>
    public double? X { get; set; }

    /// <summary>Canvas position.</summary>
    public double? Y { get; set; }

    /// <summary>Type of the node in the source tool.</summary>
    public string SourceType { get; set; }

    /// <summary>Converted or needs attention.</summary>
    public ImportItemStatus Status { get; set; }

    /// <summary>What to know and finish about the step.</summary>
    public List<ImportNote> Notes { get; set; } = [];
}

/// <summary>
/// An edge of a workflow to create.
/// </summary>
public sealed record ImportEdgeSpec(string From, string To, string Port = null);

/// <summary>
/// A trigger to create: a webhook, or an event trigger with its settings.
/// </summary>
public sealed class ImportTriggerSpec
{
    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>Secret requests are signed with, or null. Webhooks only.</summary>
    public string SecretName { get; set; }

    /// <summary>What starts its runs. Default: a webhook.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public WorkflowTriggerKind Kind { get; set; }

    /// <summary>
    /// Settings of an event trigger (camelCase, as stored). A flow trigger's <c>sourceId</c> and a polling trigger's
    /// <c>jobId</c> are filled on apply from <see cref="SourceWorkflowRef"/> and <see cref="JobRef"/>.
    /// </summary>
    public JsonObject Config { get; set; }

    /// <summary>Original id of the workflow a flow trigger watches: one of the import, or one imported before.</summary>
    public string SourceWorkflowRef { get; set; }

    /// <summary>Ref of the job of the workflow that a polling trigger runs.</summary>
    public string JobRef { get; set; }

    /// <summary>Whether it is created off, because something has to be finished first (a secret, a host, a pattern).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool NeedsAttention { get; set; }
}

/// <summary>
/// What apply did.
/// </summary>
public sealed class ImportReport
{
    /// <summary>Source tool.</summary>
    public ImportSource Source { get; set; }

    /// <summary>One row per selected item.</summary>
    public List<ImportReportItem> Items { get; set; } = [];

    /// <summary>Secrets to create.</summary>
    public List<ImportSecretRequirement> Secrets { get; set; } = [];

    /// <summary>Tokens of the webhook triggers apply created. Shown once.</summary>
    public List<ImportTriggerToken> TriggerTokens { get; set; } = [];

    /// <summary>Counts.</summary>
    public ImportPlanSummary Summary { get; set; } = new();
}

/// <summary>
/// One applied item.
/// </summary>
public sealed class ImportReportItem
{
    /// <summary>Key of the plan item.</summary>
    public string Key { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>Job or workflow.</summary>
    public ImportItemKind Kind { get; set; }

    /// <summary>Status from the plan.</summary>
    public ImportItemStatus Status { get; set; }

    /// <summary>Created, updated, unchanged, or not created.</summary>
    public string Result { get; set; }

    /// <summary>Id of the job or workflow.</summary>
    public Guid? EntityId { get; set; }

    /// <summary>Whether it is on.</summary>
    public bool IsActive { get; set; }

    /// <summary>What to finish.</summary>
    public List<ImportNote> Notes { get; set; } = [];
}

/// <summary>
/// The token of a webhook trigger that apply created.
/// </summary>
public sealed record ImportTriggerToken(string Workflow, string Trigger, string Path);
