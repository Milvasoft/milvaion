using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Fulow.Application.Workflows;

namespace Fulow.Application.GitSync;

/// <summary>
/// Kind of an item kept in a Git repository.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum GitItemKind
{
    /// <summary>A scheduled job.</summary>
    Job,

    /// <summary>A workflow.</summary>
    Workflow,

    /// <summary>An exclusion calendar.</summary>
    Calendar,

    /// <summary>A trigger of a workflow.</summary>
    Trigger,

    /// <summary>A rate limit of the project.</summary>
    RateLimit,

    /// <summary>A concurrency group of the project.</summary>
    ConcurrencyLimit,

    /// <summary>An app: a page over workflows.</summary>
    App,
}

/// <summary>
/// A file of the repository: its path relative to the sync folder, and its text.
/// </summary>
public sealed record GitOpsFile(string Path, string Content);

/// <summary>
/// A job as kept in the repository (<c>jobs/&lt;name&gt;.json</c>).
/// </summary>
public sealed class GitJobSpec
{
    /// <summary>Always <c>job</c>.</summary>
    public string Kind { get; set; } = "job";

    /// <summary>Id of the job. Kept across instances, so workflows that run it still find it.</summary>
    public Guid Id { get; set; }

    /// <summary>Name shown in the panel.</summary>
    public string DisplayName { get; set; }

    /// <summary>Description.</summary>
    public string Description { get; set; }

    /// <summary>Tags.</summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>Worker that runs it.</summary>
    public string WorkerId { get; set; }

    /// <summary>Job name in the worker.</summary>
    public string JobName { get; set; }

    /// <summary>Data sent to the job: JSON, or a text when it is not JSON.</summary>
    public JsonNode JobData { get; set; }

    /// <summary>Cron expression; null for a one-time job.</summary>
    public string Cron { get; set; }

    /// <summary>Time zone of the cron expression.</summary>
    public string TimeZoneId { get; set; }

    /// <summary>Whether it is scheduled.</summary>
    public bool IsActive { get; set; }

    /// <summary>Priority.</summary>
    public int Priority { get; set; }

    /// <summary>What happens when a run is due while one is running.</summary>
    public ConcurrentExecutionPolicy ConcurrencyPolicy { get; set; }

    /// <summary>What happens with runs missed while Fulow was down.</summary>
    public MissedRunPolicy MissedRunPolicy { get; set; }

    /// <summary>How many missed runs are caught up at most.</summary>
    public int MaxCatchUpRuns { get; set; }

    /// <summary>Timeout of a run, in seconds.</summary>
    public int? ExecutionTimeoutSeconds { get; set; }

    /// <summary>Minutes after which a run that reports nothing is a zombie.</summary>
    public int? ZombieTimeoutMinutes { get; set; }

    /// <summary>Retries in the worker.</summary>
    public int? MaxWorkerRetries { get; set; }

    /// <summary>Calendars of days it does not run on.</summary>
    public List<Guid> CalendarIds { get; set; } = [];

    /// <summary>When it switches itself off after failures.</summary>
    public JobAutoDisableSettings AutoDisable { get; set; }

    /// <summary>The workflow whose inline step it carries out; null for a job of its own.</summary>
    public Guid? OwnerWorkflowId { get; set; }

    /// <summary>The inline step it carries out.</summary>
    public Guid? OwnerStepId { get; set; }

    /// <summary>Expression that splits its runs by key for the concurrency policy, for example <c>{{ input.customerId }}</c>.</summary>
    public string ConcurrencyKey { get; set; }

    /// <summary>Active runs allowed per key (or for the job, without a key).</summary>
    public int? MaxConcurrentRuns { get; set; }

    /// <summary>The concurrency group its runs count against.</summary>
    public string ConcurrencyGroup { get; set; }

    /// <summary>Rate limits each run spends from; absent when none.</summary>
    public List<RateLimitUse> RateLimits { get; set; }
}

/// <summary>
/// A workflow as kept in the repository (<c>workflows/&lt;name&gt;.json</c>). The definition is the published one.
/// </summary>
public sealed class GitWorkflowSpec
{
    /// <summary>Always <c>workflow</c>.</summary>
    public string Kind { get; set; } = "workflow";

    /// <summary>Id of the workflow.</summary>
    public Guid Id { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>Description.</summary>
    public string Description { get; set; }

    /// <summary>Tags.</summary>
    public List<string> Tags { get; set; } = [];

    /// <summary>Whether it runs on its schedule and triggers.</summary>
    public bool IsActive { get; set; }

    /// <summary>What a failed step does to the run.</summary>
    public WorkflowFailureStrategy FailureStrategy { get; set; }

    /// <summary>Retries of a failed step.</summary>
    public int MaxStepRetries { get; set; }

    /// <summary>How often a step may ask to be retried later.</summary>
    public int MaxRetryAfter { get; set; }

    /// <summary>Timeout of a run, in seconds.</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>Cron expression; null when it is not scheduled.</summary>
    public string Cron { get; set; }

    /// <summary>Time zone of the cron expression.</summary>
    public string TimeZoneId { get; set; }

    /// <summary>What happens when a run starts while others are active.</summary>
    public WorkflowOverlapPolicy OverlapPolicy { get; set; }

    /// <summary>Active runs allowed at once.</summary>
    public int? MaxConcurrentRuns { get; set; }

    /// <summary>Expression that splits its runs by key for the overlap policy.</summary>
    public string ConcurrencyKey { get; set; }

    /// <summary>The concurrency group its runs count against.</summary>
    public string ConcurrencyGroup { get; set; }

    /// <summary>Seconds after which a run that has not ended raises an alert.</summary>
    public int? DeadlineSeconds { get; set; }

    /// <summary>Whether AI agents may run it as a tool.</summary>
    public bool ExposeAsTool { get; set; }

    /// <summary>Input of scheduled runs.</summary>
    public JsonNode ScheduleInput { get; set; }

    /// <summary>Steps, edges, input schema and notes.</summary>
    public WorkflowDefinition Definition { get; set; }
}

/// <summary>
/// An exclusion calendar as kept in the repository (<c>calendars/&lt;name&gt;.json</c>).
/// </summary>
public sealed class GitCalendarSpec
{
    /// <summary>Always <c>calendar</c>.</summary>
    public string Kind { get; set; } = "calendar";

    /// <summary>Id of the calendar.</summary>
    public Guid Id { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>Description.</summary>
    public string Description { get; set; }

    /// <summary>Single dates.</summary>
    public List<DateOnly> Dates { get; set; } = [];

    /// <summary>Date ranges.</summary>
    public List<ExclusionDateRange> DateRanges { get; set; } = [];

    /// <summary>Days of the week, 0 = Sunday.</summary>
    public List<int> Weekdays { get; set; } = [];
}

/// <summary>
/// A trigger of a workflow as kept in the repository (<c>triggers/&lt;name&gt;.json</c>).
/// </summary>
/// <remarks>
/// <para>Secrets are never in the file, only their names: every field of <see cref="Config"/> whose name ends in
/// <c>Secret</c>, every value of a <c>secretHeaders</c> object, and <see cref="Secret"/> are written as
/// <c>secret://name</c>, a secret of the project the file is pulled into. A file with anything else there is refused, so
/// a password typed into the file is not taken as a secret name.</para>
/// <para>A webhook's token is not kept either: a webhook made by a pull gets a new token, shown on its trigger in the
/// panel.</para>
/// </remarks>
public sealed class GitTriggerSpec
{
    /// <summary>Always <c>trigger</c>.</summary>
    public string Kind { get; set; } = "trigger";

    /// <summary>Id of the trigger.</summary>
    public Guid Id { get; set; }

    /// <summary>The workflow it starts.</summary>
    public Guid WorkflowId { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>What starts its runs: webhook, flow, polling, email, queue, file, form, chat, endpoint, database or webSocket.</summary>
    public WorkflowTriggerKind TriggerKind { get; set; }

    /// <summary>Whether it is on.</summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>Runs started (or requests accepted) per minute.</summary>
    public int RateLimitPerMinute { get; set; } = 60;

    /// <summary>How long a webhook request waits for its run, in seconds.</summary>
    public int? ResponseTimeoutSeconds { get; set; }

    /// <summary>The secret requests to a webhook or endpoint are signed with, as <c>secret://name</c>.</summary>
    public string Secret { get; set; }

    /// <summary>Settings of the kind, with secrets as <c>secret://name</c>.</summary>
    public JsonObject Config { get; set; }
}

/// <summary>
/// A rate limit as kept in the repository (<c>rate-limits/&lt;name&gt;.json</c>).
/// </summary>
public sealed class GitRateLimitSpec
{
    /// <summary>Always <c>rateLimit</c>.</summary>
    public string Kind { get; set; } = "rateLimit";

    /// <summary>Id of the limit.</summary>
    public Guid Id { get; set; }

    /// <summary>Name jobs and workflow steps use it by.</summary>
    public string Name { get; set; }

    /// <summary>Units allowed in one window.</summary>
    public int Limit { get; set; }

    /// <summary>Length of the window.</summary>
    public RateLimitWindow Window { get; set; }

    /// <summary>Whether each key value has its own counter.</summary>
    public bool PerKey { get; set; }

    /// <summary>Description.</summary>
    public string Description { get; set; }
}

/// <summary>
/// A concurrency group as kept in the repository (<c>concurrency-groups/&lt;name&gt;.json</c>).
/// </summary>
public sealed class GitConcurrencyGroupSpec
{
    /// <summary>Always <c>concurrencyGroup</c>.</summary>
    public string Kind { get; set; } = "concurrencyGroup";

    /// <summary>Id of the group.</summary>
    public Guid Id { get; set; }

    /// <summary>Name jobs and workflows use it by.</summary>
    public string Name { get; set; }

    /// <summary>Active runs allowed in the group at once.</summary>
    public int MaxRuns { get; set; }

    /// <summary>Description.</summary>
    public string Description { get; set; }
}

/// <summary>
/// One item read from the repository or from the project: what it is, its hash and where its file is.
/// </summary>
public sealed class GitOpsItem
{
    /// <summary><c>job:&lt;id&gt;</c>, <c>workflow:&lt;id&gt;</c> or <c>calendar:&lt;id&gt;</c>.</summary>
    public string Key => $"{GitOpsFormat.KindName(Kind)}:{Id}";

    /// <summary>Kind.</summary>
    public GitItemKind Kind { get; init; }

    /// <summary>Id.</summary>
    public Guid Id { get; init; }

    /// <summary>Name.</summary>
    public string Name { get; init; }

    /// <summary>Path of its file, relative to the sync folder.</summary>
    public string Path { get; init; }

    /// <summary>SHA-256 of its canonical JSON.</summary>
    public string Hash { get; init; }

    /// <summary>The spec: <see cref="GitJobSpec"/>, <see cref="GitWorkflowSpec"/>, <see cref="GitCalendarSpec"/> or <see cref="GitTriggerSpec"/>.</summary>
    public object Spec { get; init; }
}

/// <summary>
/// Items read from a repository, and the files that could not be read.
/// </summary>
public sealed class GitOpsSnapshot
{
    /// <summary>Items by key.</summary>
    public Dictionary<string, GitOpsItem> Items { get; } = new(StringComparer.Ordinal);

    /// <summary>Problems with files, by path.</summary>
    public List<string> Errors { get; } = [];
}

/// <summary>
/// The files Fulow keeps in a repository: one JSON file per job, workflow and calendar.
/// </summary>
/// <remarks>
/// <code>
/// fulow.json              format marker
/// jobs/&lt;name&gt;.json
/// workflows/&lt;name&gt;.json
/// calendars/&lt;name&gt;.json
/// triggers/&lt;name&gt;.json
/// rate-limits/&lt;name&gt;.json
/// concurrency-groups/&lt;name&gt;.json
/// apps/&lt;name&gt;.json
/// </code>
/// An item is known by the <c>id</c> in its file, not by the file name: renaming a file changes nothing. A file without an
/// id gets one made from its path, and the next push writes it in. Files are written the same way every time, so a push
/// with nothing changed commits nothing.
/// </remarks>
public static partial class GitOpsFormat
{
    /// <summary>Name of the format marker file.</summary>
    public const string ManifestFile = "fulow.json";

    /// <summary>Folder of jobs.</summary>
    public const string JobsFolder = "jobs";

    /// <summary>Folder of workflows.</summary>
    public const string WorkflowsFolder = "workflows";

    /// <summary>Folder of calendars.</summary>
    public const string CalendarsFolder = "calendars";

    /// <summary>Folder of triggers.</summary>
    public const string TriggersFolder = "triggers";

    /// <summary>Folder of rate limits.</summary>
    public const string RateLimitsFolder = "rate-limits";

    /// <summary>Folder of concurrency groups.</summary>
    public const string ConcurrencyGroupsFolder = "concurrency-groups";

    /// <summary>How a secret is named in a file: <c>secret://name</c>.</summary>
    public const string SecretScheme = "secret://";

    /// <summary>Version of the format.</summary>
    public const int FormatVersion = 1;

    /// <summary>Largest file read, in bytes.</summary>
    public const int MaxFileBytes = 2 * 1024 * 1024;

    /// <summary>
    /// Options of the files: camel case, enums by name, no nulls, indented.
    /// </summary>
    public static JsonSerializerOptions Json { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        // Definitions written by an older version are upgraded when they are read, as in the database.
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver
        {
            Modifiers =
            {
                static typeInfo =>
                {
                    if (typeInfo.Type == typeof(WorkflowDefinition))
                        typeInfo.OnDeserialized = static definition => WorkflowUpgrader.Upgrade((WorkflowDefinition)definition);
                }
            }
        },
        NewLine = "\n",
    };

    /// <summary>
    /// The folder name of a kind.
    /// </summary>
    public static string Folder(GitItemKind kind) => kind switch
    {
        GitItemKind.Job => JobsFolder,
        GitItemKind.Workflow => WorkflowsFolder,
        GitItemKind.Trigger => TriggersFolder,
        GitItemKind.RateLimit => RateLimitsFolder,
        GitItemKind.ConcurrencyLimit => ConcurrencyGroupsFolder,
        GitItemKind.App => AppsFolder,
        _ => CalendarsFolder,
    };

    /// <summary>
    /// The lower-case name of a kind, as in item keys.
    /// </summary>
    public static string KindName(GitItemKind kind) => kind.ToString().ToLowerInvariant();

    #region From the project

    /// <summary>The spec of a job.</summary>
    public static GitJobSpec ToSpec(ScheduledJob job) => new()
    {
        Id = job.Id,
        DisplayName = job.DisplayName,
        Description = NullIfEmpty(job.Description),
        Tags = SplitTags(job.Tags),
        WorkerId = job.WorkerId,
        JobName = job.JobNameInWorker,
        JobData = ParseData(job.JobData),
        Cron = NullIfEmpty(job.CronExpression),
        TimeZoneId = job.TimeZoneId,
        IsActive = job.IsActive,
        Priority = job.Priority,
        ConcurrencyPolicy = job.ConcurrentExecutionPolicy,
        MissedRunPolicy = job.MissedRunPolicy,
        MaxCatchUpRuns = job.MaxCatchUpRuns,
        ExecutionTimeoutSeconds = job.ExecutionTimeoutSeconds,
        ZombieTimeoutMinutes = job.ZombieTimeoutMinutes,
        MaxWorkerRetries = job.MaxWorkerRetries,
        CalendarIds = [.. (job.ExclusionCalendarIds ?? []).Order()],
        AutoDisable = job.AutoDisableSettings,
        OwnerWorkflowId = job.OwnerWorkflowId,
        OwnerStepId = job.OwnerStepId,
        ConcurrencyKey = NullIfEmpty(job.ConcurrencyKey),
        MaxConcurrentRuns = job.MaxConcurrentRuns,
        ConcurrencyGroup = NullIfEmpty(job.ConcurrencyGroup),
        // Absent rather than empty, so the files of jobs without limits stay as they were.
        RateLimits = job.RateLimits is { Count: > 0 } uses ? [.. uses] : null,
    };

    /// <summary>The spec of a workflow, with its published definition.</summary>
    public static GitWorkflowSpec ToSpec(Workflow workflow) => new()
    {
        Id = workflow.Id,
        Name = workflow.Name,
        Description = NullIfEmpty(workflow.Description),
        Tags = SplitTags(workflow.Tags),
        IsActive = workflow.IsActive,
        FailureStrategy = workflow.FailureStrategy,
        MaxStepRetries = workflow.MaxStepRetries,
        MaxRetryAfter = workflow.MaxRetryAfter,
        TimeoutSeconds = workflow.TimeoutSeconds,
        Cron = NullIfEmpty(workflow.CronExpression),
        TimeZoneId = workflow.TimeZoneId,
        OverlapPolicy = workflow.OverlapPolicy,
        MaxConcurrentRuns = workflow.MaxConcurrentRuns,
        ConcurrencyKey = NullIfEmpty(workflow.ConcurrencyKey),
        ConcurrencyGroup = NullIfEmpty(workflow.ConcurrencyGroup),
        DeadlineSeconds = workflow.DeadlineSeconds,
        ExposeAsTool = workflow.ExposeAsTool,
        ScheduleInput = ParseData(workflow.ScheduleInput),
        Definition = Canonical(workflow.Definition),
    };

    // Through the file format and back: a definition read from a file is upgraded on the way, so one from the database
    // takes the same way to hash the same.
    private static WorkflowDefinition Canonical(WorkflowDefinition definition)
        => JsonSerializer.Deserialize<WorkflowDefinition>(JsonSerializer.Serialize(definition ?? new WorkflowDefinition(), Json), Json);

    /// <summary>The spec of a calendar.</summary>
    public static GitCalendarSpec ToSpec(ExclusionCalendar calendar) => new()
    {
        Id = calendar.Id,
        Name = calendar.Name,
        Description = NullIfEmpty(calendar.Description),
        Dates = [.. (calendar.Dates ?? []).Order()],
        DateRanges = [.. (calendar.DateRanges ?? []).OrderBy(r => r.Start).ThenBy(r => r.End)],
        Weekdays = [.. (calendar.Weekdays ?? []).Order()],
    };

    /// <summary>The spec of a rate limit.</summary>
    public static GitRateLimitSpec ToSpec(RateLimit limit) => new()
    {
        Id = limit.Id,
        Name = limit.Name,
        Limit = limit.Limit,
        Window = limit.Window,
        PerKey = limit.PerKey,
        Description = NullIfEmpty(limit.Description),
    };

    /// <summary>The spec of a concurrency group.</summary>
    public static GitConcurrencyGroupSpec ToSpec(ConcurrencyLimit group) => new()
    {
        Id = group.Id,
        Name = group.Name,
        MaxRuns = group.MaxRuns,
        Description = NullIfEmpty(group.Description),
    };

    /// <summary>The spec of a trigger, with secrets as <c>secret://name</c>.</summary>
    public static GitTriggerSpec ToSpec(WorkflowTrigger trigger) => new()
    {
        Id = trigger.Id,
        WorkflowId = trigger.WorkflowId,
        Name = trigger.Name,
        TriggerKind = trigger.Kind,
        IsEnabled = trigger.IsEnabled,
        RateLimitPerMinute = trigger.RateLimitPerMinute,
        ResponseTimeoutSeconds = trigger.ResponseTimeoutSeconds,
        Secret = trigger.SecretName == null ? null : SecretScheme + trigger.SecretName,
        Config = ParseData(trigger.Config) is JsonObject config ? SecretsToReferences(config) : null,
    };

    /// <summary>
    /// The settings with the names of their secrets written as <c>secret://name</c>.
    /// </summary>
    public static JsonObject SecretsToReferences(JsonObject config) => (JsonObject)MapSecrets(config.DeepClone(), inSecretHeaders: false, name => SecretScheme + name, null);

    /// <summary>
    /// The settings with <c>secret://name</c> back to the names of the secrets.
    /// </summary>
    /// <exception cref="FormatException">A secret field holds something other than a <c>secret://</c> reference.</exception>
    public static JsonObject ReferencesToSecrets(JsonObject config)
    {
        var errors = new List<string>();
        var result = (JsonObject)MapSecrets(config.DeepClone(), inSecretHeaders: false, value =>
        {
            if (!value.StartsWith(SecretScheme, StringComparison.Ordinal) || value.Length == SecretScheme.Length)
                return null;

            return value[SecretScheme.Length..];
        }, errors);

        return errors.Count == 0 ? result : throw new FormatException(string.Join(" ", errors));
    }

    private static JsonNode MapSecrets(JsonNode node, bool inSecretHeaders, Func<string, string> map, List<string> errors, string path = "config")
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var (key, child) in obj.ToList())
                {
                    var childPath = $"{path}.{key}";

                    if (child is JsonValue value && value.GetValueKind() == JsonValueKind.String
                        && (inSecretHeaders || key.EndsWith("Secret", StringComparison.Ordinal) && key.Length > "Secret".Length))
                    {
                        var mapped = map(value.GetValue<string>());

                        if (mapped == null)
                            errors?.Add($"{childPath}: Write a secret as secret://name, the name of a secret of the project; never its value.");
                        else
                            obj[key] = mapped;
                    }
                    else if (child != null)
                    {
                        obj[key] = MapSecrets(child.DeepClone(), string.Equals(key, "secretHeaders", StringComparison.Ordinal), map, errors, childPath);
                    }
                }

                return obj;

            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] != null)
                        array[i] = MapSecrets(array[i].DeepClone(), false, map, errors, $"{path}[{i}]");
                }

                return array;

            default:
                return node;
        }
    }

    /// <summary>
    /// The items of a project. External jobs belong to the scheduler that reports them and are left out.
    /// </summary>
    public static GitOpsSnapshot FromProject(IEnumerable<ScheduledJob> jobs,
                                             IEnumerable<Workflow> workflows,
                                             IEnumerable<ExclusionCalendar> calendars,
                                             IEnumerable<WorkflowTrigger> triggers = null,
                                             IEnumerable<RateLimit> rateLimits = null,
                                             IEnumerable<ConcurrencyLimit> concurrencyGroups = null,
                                             IEnumerable<FulowApp> apps = null)
    {
        var snapshot = new GitOpsSnapshot();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var job in jobs.Where(j => !j.IsExternal).OrderBy(j => j.DisplayName, StringComparer.Ordinal).ThenBy(j => j.Id))
            Add(snapshot, GitItemKind.Job, job.Id, job.DisplayName ?? job.JobNameInWorker, ToSpec(job), used);

        foreach (var workflow in workflows.OrderBy(w => w.Name, StringComparer.Ordinal).ThenBy(w => w.Id))
            Add(snapshot, GitItemKind.Workflow, workflow.Id, workflow.Name, ToSpec(workflow), used);

        foreach (var calendar in calendars.OrderBy(c => c.Name, StringComparer.Ordinal).ThenBy(c => c.Id))
            Add(snapshot, GitItemKind.Calendar, calendar.Id, calendar.Name, ToSpec(calendar), used);

        foreach (var trigger in (triggers ?? []).OrderBy(t => t.Name, StringComparer.Ordinal).ThenBy(t => t.Id))
            Add(snapshot, GitItemKind.Trigger, trigger.Id, trigger.Name, ToSpec(trigger), used);

        foreach (var limit in (rateLimits ?? []).OrderBy(l => l.Name, StringComparer.Ordinal).ThenBy(l => l.Id))
            Add(snapshot, GitItemKind.RateLimit, limit.Id, limit.Name, ToSpec(limit), used);

        foreach (var group in (concurrencyGroups ?? []).OrderBy(g => g.Name, StringComparer.Ordinal).ThenBy(g => g.Id))
            Add(snapshot, GitItemKind.ConcurrencyLimit, group.Id, group.Name, ToSpec(group), used);

        foreach (var app in (apps ?? []).OrderBy(a => a.Name, StringComparer.Ordinal).ThenBy(a => a.Id))
            Add(snapshot, GitItemKind.App, app.Id, app.Name, ToSpec(app), used);

        return snapshot;
    }

    private static void Add(GitOpsSnapshot snapshot, GitItemKind kind, Guid id, string name, object spec, HashSet<string> used)
    {
        var slug = Slug(name);
        var path = $"{Folder(kind)}/{slug}.json";

        // Two items with the same name: the second one's file carries the start of its id.
        if (!used.Add(path))
        {
            path = $"{Folder(kind)}/{slug}-{id.ToString("N")[..8]}.json";
            used.Add(path);
        }

        var item = new GitOpsItem { Kind = kind, Id = id, Name = name, Path = path, Spec = spec, Hash = Hash(spec) };

        snapshot.Items[item.Key] = item;
    }

    #endregion

    #region Files

    /// <summary>
    /// The files of a snapshot, the format marker first.
    /// </summary>
    public static List<GitOpsFile> ToFiles(GitOpsSnapshot snapshot)
    {
        var files = new List<GitOpsFile>
        {
            new(ManifestFile, new JsonObject
            {
                ["format"] = "fulow-gitops",
                ["version"] = FormatVersion,
                ["note"] = "Jobs, workflows, calendars, triggers, rate limits and concurrency groups of a Fulow project. Pull applies changes made here; push writes the project's state. Secrets are written as secret://name.",
            }.ToJsonString(Json) + "\n"),
        };

        files.AddRange(snapshot.Items.Values.OrderBy(i => i.Path, StringComparer.Ordinal).Select(i => new GitOpsFile(i.Path, Serialize(i.Spec) + "\n")));

        return files;
    }

    /// <summary>
    /// Reads the files of a repository. Files outside the four folders and files that are not JSON are ignored; files that
    /// cannot be read as their kind are reported in <see cref="GitOpsSnapshot.Errors"/>.
    /// </summary>
    public static GitOpsSnapshot Read(IEnumerable<GitOpsFile> files)
    {
        var snapshot = new GitOpsSnapshot();

        foreach (var file in files.OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            var path = file.Path.Replace('\\', '/').TrimStart('/');
            var folder = path.Split('/')[0];

            GitItemKind? kind = folder switch
            {
                JobsFolder => GitItemKind.Job,
                WorkflowsFolder => GitItemKind.Workflow,
                CalendarsFolder => GitItemKind.Calendar,
                TriggersFolder => GitItemKind.Trigger,
                RateLimitsFolder => GitItemKind.RateLimit,
                ConcurrencyGroupsFolder => GitItemKind.ConcurrencyLimit,
                AppsFolder => GitItemKind.App,
                _ => null,
            };

            if (kind == null || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                continue;

            if (Encoding.UTF8.GetByteCount(file.Content ?? string.Empty) > MaxFileBytes)
            {
                snapshot.Errors.Add($"{path}: The file is larger than {MaxFileBytes / 1024 / 1024} MB.");
                continue;
            }

            try
            {
                var item = ReadItem(kind.Value, path, file.Content);

                if (snapshot.Items.TryGetValue(item.Key, out var other))
                {
                    snapshot.Errors.Add($"{path}: The id {item.Id} is used by {other.Path} as well. Each item needs its own id.");
                    continue;
                }

                snapshot.Items[item.Key] = item;
            }
            catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or NotSupportedException)
            {
                snapshot.Errors.Add($"{path}: {ex.Message}");
            }
        }

        return snapshot;
    }

    private static GitOpsItem ReadItem(GitItemKind kind, string path, string content)
    {
        object spec;
        Guid id;
        string name;

        switch (kind)
        {
            case GitItemKind.Job:
                var job = JsonSerializer.Deserialize<GitJobSpec>(content, Json) ?? throw new FormatException("The file is empty.");

                if (string.IsNullOrWhiteSpace(job.JobName) && string.IsNullOrWhiteSpace(job.WorkerId))
                    throw new FormatException("A job needs workerId and jobName.");

                job.Kind = "job";
                job.Id = id = job.Id == Guid.Empty ? IdFromPath(path) : job.Id;
                job.Tags ??= [];
                job.CalendarIds = [.. (job.CalendarIds ?? []).Order()];
                job.TimeZoneId ??= ScheduledJob.DefaultTimeZoneId;
                job.RateLimits = job.RateLimits is { Count: > 0 } ? job.RateLimits : null;
                name = job.DisplayName ?? job.JobName;
                spec = job;
                break;

            case GitItemKind.Workflow:
                var workflow = JsonSerializer.Deserialize<GitWorkflowSpec>(content, Json) ?? throw new FormatException("The file is empty.");

                if (string.IsNullOrWhiteSpace(workflow.Name))
                    throw new FormatException("A workflow needs a name.");

                workflow.Kind = "workflow";
                workflow.Id = id = workflow.Id == Guid.Empty ? IdFromPath(path) : workflow.Id;
                workflow.Tags ??= [];
                workflow.Definition ??= new WorkflowDefinition();
                workflow.TimeZoneId ??= ScheduledJob.DefaultTimeZoneId;
                name = workflow.Name;
                spec = workflow;
                break;

            case GitItemKind.Trigger:
                var trigger = JsonSerializer.Deserialize<GitTriggerSpec>(content, Json) ?? throw new FormatException("The file is empty.");

                if (string.IsNullOrWhiteSpace(trigger.Name))
                    throw new FormatException("A trigger needs a name.");

                if (trigger.WorkflowId == Guid.Empty)
                    throw new FormatException("A trigger needs the workflowId of the workflow it starts.");

                if (trigger.Secret != null && (!trigger.Secret.StartsWith(SecretScheme, StringComparison.Ordinal) || trigger.Secret.Length == SecretScheme.Length))
                    throw new FormatException("secret: Write the signing secret as secret://name; never its value.");

                // Checked here so a file with a password in it is refused before anything is planned.
                if (trigger.Config != null)
                    ReferencesToSecrets(trigger.Config);

                trigger.Kind = "trigger";
                trigger.Id = id = trigger.Id == Guid.Empty ? IdFromPath(path) : trigger.Id;
                name = trigger.Name;
                spec = trigger;
                break;

            case GitItemKind.RateLimit:
                var limit = JsonSerializer.Deserialize<GitRateLimitSpec>(content, Json) ?? throw new FormatException("The file is empty.");

                if (string.IsNullOrWhiteSpace(limit.Name))
                    throw new FormatException("A rate limit needs a name.");

                limit.Kind = "rateLimit";
                limit.Id = id = limit.Id == Guid.Empty ? IdFromPath(path) : limit.Id;
                name = limit.Name;
                spec = limit;
                break;

            case GitItemKind.ConcurrencyLimit:
                var group = JsonSerializer.Deserialize<GitConcurrencyGroupSpec>(content, Json) ?? throw new FormatException("The file is empty.");

                if (string.IsNullOrWhiteSpace(group.Name))
                    throw new FormatException("A concurrency group needs a name.");

                group.Kind = "concurrencyGroup";
                group.Id = id = group.Id == Guid.Empty ? IdFromPath(path) : group.Id;
                name = group.Name;
                spec = group;
                break;

            case GitItemKind.App:
                var app = ReadApp(path, content);

                id = app.Id;
                name = app.Name;
                spec = app;
                break;

            default:
                var calendar = JsonSerializer.Deserialize<GitCalendarSpec>(content, Json) ?? throw new FormatException("The file is empty.");

                if (string.IsNullOrWhiteSpace(calendar.Name))
                    throw new FormatException("A calendar needs a name.");

                calendar.Kind = "calendar";
                calendar.Id = id = calendar.Id == Guid.Empty ? IdFromPath(path) : calendar.Id;
                calendar.Dates = [.. (calendar.Dates ?? []).Order()];
                calendar.DateRanges = [.. (calendar.DateRanges ?? []).OrderBy(r => r.Start).ThenBy(r => r.End)];
                calendar.Weekdays = [.. (calendar.Weekdays ?? []).Order()];
                name = calendar.Name;
                spec = calendar;
                break;
        }

        return new GitOpsItem { Kind = kind, Id = id, Name = name, Path = path, Spec = spec, Hash = Hash(spec) };
    }

    #endregion

    #region Helpers

    /// <summary>
    /// The spec as the text of its file.
    /// </summary>
    public static string Serialize(object spec) => JsonSerializer.Serialize(spec, spec.GetType(), Json);

    /// <summary>
    /// SHA-256 of the spec's file text. Two specs with the same content have the same hash, whatever the formatting of
    /// the file they were read from.
    /// </summary>
    public static string Hash(object spec) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Serialize(spec))));

    /// <summary>
    /// A file name from a name: lower-case letters, digits and dashes.
    /// </summary>
    public static string Slug(string name)
    {
        // Accents go (ü → u) before everything that is not a letter or digit becomes a dash.
        var plain = string.Concat((name ?? string.Empty).Normalize(NormalizationForm.FormD).Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark));
        var text = NonSlug().Replace(plain.Replace('ı', 'i').ToLowerInvariant(), "-").Trim('-');

        if (text.Length > 80)
            text = text[..80].TrimEnd('-');

        return text.Length == 0 ? "item" : text;
    }

    /// <summary>
    /// A stable id for a file written without one.
    /// </summary>
    public static Guid IdFromPath(string path)
    {
        // The prefix is from before Milvaion was renamed Fulow; it stays, or every file written without an id gets a new one.
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"milvaion-gitops:{path.ToLowerInvariant()}"))[..16];

        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);

        return new Guid(bytes);
    }

    /// <summary>
    /// Job data or schedule input as JSON; text that is not JSON stays text.
    /// </summary>
    public static JsonNode ParseData(string data)
    {
        if (string.IsNullOrWhiteSpace(data))
            return null;

        try
        {
            return JsonNode.Parse(data);
        }
        catch (JsonException)
        {
            return JsonValue.Create(data);
        }
    }

    /// <summary>
    /// Job data or schedule input as stored: JSON text, or the text itself.
    /// </summary>
    public static string DataText(JsonNode data) => data switch
    {
        null => null,
        JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
        _ => data.ToJsonString(),
    };

    private static List<string> SplitTags(string tags) => string.IsNullOrWhiteSpace(tags) ? [] : [.. tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static string NullIfEmpty(string text) => string.IsNullOrWhiteSpace(text) ? null : text;

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NonSlug();

    #endregion
}
