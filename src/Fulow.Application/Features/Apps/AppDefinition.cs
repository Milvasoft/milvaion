using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Fulow.Application.Features.Apps;

/// <summary>
/// The page of an app: components in order on a grid of 12 columns. Stored as JSON in <c>FulowApp.Definition</c>.
/// </summary>
public sealed partial class AppDefinition
{
    /// <summary>Most components on a page.</summary>
    public const int MaxComponents = 100;

    /// <summary>Columns of the grid.</summary>
    public const int GridColumns = 12;

    /// <summary>Most rows a component may be tall; a row is 40 pixels.</summary>
    public const int MaxRows = 30;

    /// <summary>Lowest row a component may start at.</summary>
    public const int MaxRow = 2000;

    /// <summary>Longest a form or a button waits for its run when it sets nothing, in seconds.</summary>
    public const int DefaultTimeoutSeconds = 30;

    /// <summary>Longest code of a code component, in characters.</summary>
    public const int MaxCodeLength = 100_000;

    /// <summary>Most named workflows one code component may start.</summary>
    public const int MaxActions = 20;

    /// <summary>The kinds of component.</summary>
    public static readonly string[] Types = [AppComponentTypes.Text, AppComponentTypes.Form, AppComponentTypes.Button, AppComponentTypes.Table, AppComponentTypes.Chart, AppComponentTypes.Kv, AppComponentTypes.Runs, AppComponentTypes.Code];

    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>
    /// The components. Each sits where its <c>x</c> and <c>y</c> put it; without them (pages made before placement) they
    /// follow each other in this order, in rows of 12 columns.
    /// </summary>
    public List<AppComponent> Components { get; set; } = [];

    /// <summary>Whether the published page takes the whole window: without the app's name, frames and margins.</summary>
    public bool? FullPage { get; set; }

    /// <summary>The component of an id.</summary>
    public AppComponent Find(string id) => Components.Find(c => c.Id == id);

    /// <summary>The workflows the app's components start or read.</summary>
    public IEnumerable<Guid> WorkflowIds() => Components.Where(c => c.WorkflowId.HasValue).Select(c => c.WorkflowId.Value)
                                                         .Concat(Components.Where(c => c.Source?.WorkflowId != null).Select(c => c.Source.WorkflowId.Value))
                                                         .Concat(Components.SelectMany(c => c.Actions ?? []).Where(a => a.WorkflowId.HasValue).Select(a => a.WorkflowId.Value))
                                                         .Distinct();

    /// <summary>The jobs the app's components start or read.</summary>
    public IEnumerable<Guid> JobIds() => Components.Where(c => c.JobId.HasValue).Select(c => c.JobId.Value)
                                                    .Concat(Components.Where(c => c.Source?.JobId != null).Select(c => c.Source.JobId.Value))
                                                    .Concat(Components.SelectMany(c => c.Actions ?? []).Where(a => a.JobId.HasValue).Select(a => a.JobId.Value))
                                                    .Distinct();

    /// <summary>Reads stored components.</summary>
    public static AppDefinition Read(string json) => string.IsNullOrWhiteSpace(json) ? new AppDefinition() : JsonSerializer.Deserialize<AppDefinition>(json, _jsonOptions) ?? new AppDefinition();

    /// <summary>The components as stored.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, _jsonOptions);

    /// <summary>The components as a JSON node, for an API answer.</summary>
    public JsonNode ToNode() => JsonSerializer.SerializeToNode(this, _jsonOptions);

    /// <summary>
    /// Reads and checks components sent by a user. The workflows and jobs they name are checked by the caller, against the
    /// project.
    /// </summary>
    public static AppDefinition Parse(JsonNode json, out List<string> errors)
    {
        errors = [];

        AppDefinition definition;

        try
        {
            definition = json is null ? new AppDefinition() : json.Deserialize<AppDefinition>(_jsonOptions) ?? new AppDefinition();
        }
        catch (JsonException ex)
        {
            errors.Add($"The page cannot be read: {ex.Message}");
            return null;
        }

        definition.Components = [.. (definition.Components ?? []).Where(c => c != null)];

        if (definition.Components.Count > MaxComponents)
            errors.Add($"An app has at most {MaxComponents} components.");

        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (var component in definition.Components)
            component.Check(errors, ids);

        foreach (var component in definition.Components.Where(c => c.Source?.Kind == AppSourceKinds.Component))
        {
            var source = definition.Find(component.Source.ComponentId);

            if (source == null || source == component || !source.StartsRuns)
                errors.Add($"{component.Id}: Its data comes from a form, a button or a code component of the page that starts a workflow or a job; name its id.");
        }

        return errors.Count == 0 ? definition : null;
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]{0,39}$")]
    internal static partial Regex IdRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,64}(\.[A-Za-z0-9_-]{1,64}){0,9}$")]
    internal static partial Regex PathRegex();

    [GeneratedRegex("^[a-z0-9][a-z0-9._-]{0,99}$")]
    internal static partial Regex NamespaceRegex();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._\\-:/@]{0,199}$")]
    internal static partial Regex KeyRegex();
}

/// <summary>The kinds of component.</summary>
public static class AppComponentTypes
{
    /// <summary>A heading or a paragraph.</summary>
    public const string Text = "text";

    /// <summary>The input schema of a workflow, or the data of a job, as a form; sending it starts a run.</summary>
    public const string Form = "form";

    /// <summary>A button that starts a run with a fixed input.</summary>
    public const string Button = "button";

    /// <summary>A list of rows from a data source.</summary>
    public const string Table = "table";

    /// <summary>A bar, line or pie chart of rows from a data source.</summary>
    public const string Chart = "chart";

    /// <summary>One value of the key/value store.</summary>
    public const string Kv = "kv";

    /// <summary>The latest runs of a workflow or a job.</summary>
    public const string Runs = "runs";

    /// <summary>
    /// HTML, CSS and JavaScript of the app's author, run in a sandboxed frame. It may start workflows and jobs and read one
    /// data source, through the page; it never sees the visitor's session.
    /// </summary>
    public const string Code = "code";
}

/// <summary>A workflow or a job code starts by name.</summary>
public sealed class AppAction
{
    /// <summary>The name the code calls it by: a letter, then up to 39 letters, digits, '_' and '-'.</summary>
    public string Name { get; set; }

    /// <summary>The workflow it starts; or <see cref="JobId"/>.</summary>
    public Guid? WorkflowId { get; set; }

    /// <summary>The job it starts; or <see cref="WorkflowId"/>.</summary>
    public Guid? JobId { get; set; }

    /// <summary>Whether <c>fulow.run</c> waits for the result. Default: yes.</summary>
    public bool? WaitForResult { get; set; }

    /// <summary>Longest wait in seconds, 1 to 60.</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>The wait in seconds.</summary>
    [JsonIgnore]
    public int Timeout => TimeoutSeconds ?? AppDefinition.DefaultTimeoutSeconds;

    internal void Check(List<string> errors, string component, HashSet<string> names)
    {
        Name = string.IsNullOrWhiteSpace(Name) ? null : Name.Trim();

        if (Name == null || !AppDefinition.IdRegex().IsMatch(Name))
            errors.Add($"{component}: An action name is a letter, then up to 39 letters, digits, '_' and '-'.");
        else if (!names.Add(Name))
            errors.Add($"{component}: Two actions are named {Name}.");

        if (WorkflowId == Guid.Empty)
            WorkflowId = null;

        if (JobId == Guid.Empty)
            JobId = null;

        if ((WorkflowId == null) == (JobId == null))
            errors.Add($"{component}: Choose the workflow or the job of the action {Name}, one of them.");

        if (TimeoutSeconds is < 1 or > 60)
            errors.Add($"{component}: The wait of the action {Name} is 1 to 60 seconds.");

        if (WaitForResult != false)
            WaitForResult = null;
    }
}

/// <summary>What a run of a component starts (a workflow, or a job when <c>JobId</c> is set) and how long the page waits for it.</summary>
public sealed record AppRunTarget(Guid? WorkflowId, bool Wait, int TimeoutSeconds, string ResultPath, Guid? JobId = null);

/// <summary>Where a table or a chart reads its rows.</summary>
public static class AppSourceKinds
{
    /// <summary>The results of the latest completed run of a workflow or a job.</summary>
    public const string LastRun = "lastRun";

    /// <summary>The result of a form or a button of the page, once it has run.</summary>
    public const string Component = "component";

    /// <summary>A value of the key/value store.</summary>
    public const string Kv = "kv";

    /// <summary>A read-only Fulow tool, with fixed arguments, run as the user who opens the app.</summary>
    public const string Tool = "tool";
}

/// <summary>
/// The tools a table or a chart may read from, such as one the assistant showed and the user pinned. All of them only read.
/// </summary>
public static class AppToolSources
{
    /// <summary>Longest arguments, as JSON.</summary>
    public const int MaxArgumentsLength = 2_000;

    /// <summary>The tools.</summary>
    public static IReadOnlySet<string> Allowed { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "get_overview", "get_system_health", "get_queue_stats", "get_resource_usage", "get_job_statistics", "get_latest_report",
        "list_jobs", "list_workers", "list_workflows", "list_workflow_runs", "list_occurrences", "list_failures", "summarize_logs",
    };
}

/// <summary>
/// A component of an app. Which settings apply depends on <see cref="Type"/>; the others are left out.
/// </summary>
public sealed class AppComponent
{
    /// <summary>Id, unique on the page: a letter, then letters, digits, '_' and '-'.</summary>
    public string Id { get; set; }

    /// <summary>text, form, button, table, chart, kv, runs or code.</summary>
    public string Type { get; set; }

    /// <summary>Heading shown above the component.</summary>
    public string Title { get; set; }

    /// <summary>Columns of the 12-column grid it takes.</summary>
    public int Width { get; set; } = AppDefinition.GridColumns;

    /// <summary>Rows it is tall, 1 to 30, a row being 40 pixels. Empty: as tall as its content.</summary>
    public int? Height { get; set; }

    /// <summary>The column it starts at, 0 to 11. Empty: after the component before it.</summary>
    public int? X { get; set; }

    /// <summary>The row it starts at, from 0. Empty: after the component before it.</summary>
    public int? Y { get; set; }

    /// <summary>Whether it grows with its content past <see cref="Height"/>, which is then where it starts.</summary>
    public bool? AutoHeight { get; set; }

    /// <summary>Text: the text. Kv: a label.</summary>
    public string Text { get; set; }

    /// <summary>Text: heading, body or note.</summary>
    public string Variant { get; set; }

    /// <summary>Form, button, runs, code: the workflow; or <see cref="JobId"/>.</summary>
    public Guid? WorkflowId { get; set; }

    /// <summary>Form, button, runs, code: the job; or <see cref="WorkflowId"/>.</summary>
    public Guid? JobId { get; set; }

    /// <summary>Form and button: text of the button.</summary>
    public string Label { get; set; }

    /// <summary>Button: the input of the run.</summary>
    public JsonObject Input { get; set; }

    /// <summary>Button: asks this before running.</summary>
    public string Confirm { get; set; }

    /// <summary>Form and button: waits for the run and shows its result.</summary>
    public bool? WaitForResult { get; set; }

    /// <summary>Form and button: longest wait, 1 to 60 seconds.</summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>Form and button: dot path of the result to show. Table, chart, kv: path in the data.</summary>
    public string Path { get; set; }

    /// <summary>Table and chart: where the rows come from.</summary>
    public AppDataSource Source { get; set; }

    /// <summary>Table: the columns to show, in order. Empty shows every key of the rows.</summary>
    public List<string> Columns { get; set; }

    /// <summary>Chart: bar, line or pie.</summary>
    public string ChartType { get; set; }

    /// <summary>Chart: the key of the labels.</summary>
    public string XField { get; set; }

    /// <summary>Chart: the keys of the values.</summary>
    public List<string> YFields { get; set; }

    /// <summary>Kv: the namespace; default when empty.</summary>
    public string Namespace { get; set; }

    /// <summary>Kv: the key.</summary>
    public string Key { get; set; }

    /// <summary>Runs: how many, 1 to 50.</summary>
    public int? Limit { get; set; }

    /// <summary>Code: the HTML, with its styles and scripts, of the frame.</summary>
    public string Code { get; set; }

    /// <summary>Code: workflows and jobs the code starts by name with <c>fulow.run("name", input)</c>, besides its own.</summary>
    public List<AppAction> Actions { get; set; }

    /// <summary>Whether the component starts runs: a form, a button, or code that names a workflow or a job or has actions.</summary>
    [JsonIgnore]
    public bool StartsRuns => ((WorkflowId.HasValue || JobId.HasValue) && Type is (AppComponentTypes.Form or AppComponentTypes.Button or AppComponentTypes.Code))
                              || (Type == AppComponentTypes.Code && Actions?.Count > 0);

    /// <summary>
    /// What a run of the component starts: its own workflow or job when <paramref name="action"/> is empty, else the named
    /// action of code. Null when there is none.
    /// </summary>
    public AppRunTarget RunTarget(string action)
    {
        if (string.IsNullOrEmpty(action))
        {
            if ((!WorkflowId.HasValue && !JobId.HasValue) || Type is not (AppComponentTypes.Form or AppComponentTypes.Button or AppComponentTypes.Code))
                return null;

            // Code gets the whole result; it picks what it needs.
            return new AppRunTarget(WorkflowId, WaitForResult == true, Timeout, Type == AppComponentTypes.Code ? null : Path, JobId);
        }

        var found = Type == AppComponentTypes.Code ? Actions?.Find(a => a.Name == action) : null;

        return found != null && (found.WorkflowId.HasValue || found.JobId.HasValue)
            ? new AppRunTarget(found.WorkflowId, found.WaitForResult != false, found.Timeout, null, found.JobId)
            : null;
    }

    /// <summary>How long a form or a button waits.</summary>
    [JsonIgnore]
    public int Timeout => TimeoutSeconds ?? AppDefinition.DefaultTimeoutSeconds;

    internal void Check(List<string> errors, HashSet<string> ids)
    {
        Id = Clean(Id);
        Type = Clean(Type)?.ToLowerInvariant();
        Title = Clean(Title);
        Label = Clean(Label);
        Confirm = Clean(Confirm);
        Path = Clean(Path);
        Text = Text?.Trim().Length > 0 ? Text.Trim() : null;
        Code = string.IsNullOrWhiteSpace(Code) ? null : Code;
        Variant = Clean(Variant)?.ToLowerInvariant();
        ChartType = Clean(ChartType)?.ToLowerInvariant();
        XField = Clean(XField);
        Namespace = Clean(Namespace);
        Key = Clean(Key);
        Columns = Columns?.Select(Clean).Where(c => c != null).Distinct().ToList();
        YFields = YFields?.Select(Clean).Where(c => c != null).Distinct().ToList();

        var name = Id ?? "A component";

        if (Id == null || !AppDefinition.IdRegex().IsMatch(Id))
            errors.Add($"{name}: The id is a letter, then up to 39 letters, digits, '_' and '-'.");
        else if (!ids.Add(Id))
            errors.Add($"{name}: Two components have this id.");

        if (!AppDefinition.Types.Contains(Type))
            errors.Add($"{name}: The type is one of {string.Join(", ", AppDefinition.Types)}.");

        if (Width is < 1 or > AppDefinition.GridColumns)
            errors.Add($"{name}: The width is 1 to {AppDefinition.GridColumns} columns.");

        if (Height is < 1 or > AppDefinition.MaxRows)
            errors.Add($"{name}: The height is 1 to {AppDefinition.MaxRows} rows.");

        if (X is < 0 || X + Width > AppDefinition.GridColumns)
            errors.Add($"{name}: The column and the width fit in {AppDefinition.GridColumns} columns.");

        if (Y is < 0 or > AppDefinition.MaxRow)
            errors.Add($"{name}: The row is 0 to {AppDefinition.MaxRow}.");

        if ((X == null) != (Y == null))
            errors.Add($"{name}: Give both the column (x) and the row (y), or neither.");

        if (AutoHeight != true)
            AutoHeight = null;

        Length(errors, name, Title, "title", 200);
        Length(errors, name, Label, "label", 50);
        Length(errors, name, Confirm, "confirm", 500);
        Length(errors, name, Text, "text", 5000);

        if (Path != null && !AppDefinition.PathRegex().IsMatch(Path))
            errors.Add($"{name}: The path is keys of letters, digits, '_' and '-' joined with dots.");

        if (TimeoutSeconds is < 1 or > 60)
            errors.Add($"{name}: The wait is 1 to 60 seconds.");

        if (Input != null && Input.ToJsonString().Length > 20_000)
            errors.Add($"{name}: The input is at most 20,000 characters.");

        switch (Type)
        {
            case AppComponentTypes.Text:
                if (Text == null)
                    errors.Add($"{name}: Write the text.");

                if (Variant is not (null or "heading" or "body" or "note"))
                    errors.Add($"{name}: The style is heading, body or note.");

                break;

            case AppComponentTypes.Form:
            case AppComponentTypes.Button:
            case AppComponentTypes.Runs:
                if (WorkflowId == Guid.Empty)
                    WorkflowId = null;

                if (JobId == Guid.Empty)
                    JobId = null;

                if ((WorkflowId == null) == (JobId == null))
                    errors.Add($"{name}: Choose the workflow or the job, one of them.");

                if (Type == AppComponentTypes.Runs && Limit is < 1 or > 50)
                    errors.Add($"{name}: Show 1 to 50 runs.");

                break;

            case AppComponentTypes.Table:
            case AppComponentTypes.Chart:
                if (Source == null)
                    errors.Add($"{name}: Choose where its data comes from.");
                else
                    Source.Check(errors, name);

                if (Columns?.Count > 30)
                    errors.Add($"{name}: At most 30 columns.");

                if (Type == AppComponentTypes.Chart)
                {
                    if (ChartType is not (null or "bar" or "line" or "pie"))
                        errors.Add($"{name}: The chart is bar, line or pie.");

                    if (XField == null || YFields == null || YFields.Count == 0 || YFields.Count > 8)
                        errors.Add($"{name}: Name the key of the labels and 1 to 8 keys of values.");
                }

                break;

            case AppComponentTypes.Code:
                if (Code == null)
                    errors.Add($"{name}: Write the code.");
                else if (Code.Length > AppDefinition.MaxCodeLength)
                    errors.Add($"{name}: The code is at most {AppDefinition.MaxCodeLength:N0} characters.");

                if (WorkflowId == Guid.Empty)
                    WorkflowId = null;

                if (JobId == Guid.Empty)
                    JobId = null;

                if (WorkflowId != null && JobId != null)
                    errors.Add($"{name}: Code starts a workflow or a job of its own, not both; name the other as an action.");

                Source?.Check(errors, name);

                if (Actions?.Count > AppDefinition.MaxActions)
                    errors.Add($"{name}: At most {AppDefinition.MaxActions} actions.");

                var actionNames = new HashSet<string>(StringComparer.Ordinal);

                foreach (var action in Actions ?? [])
                    action.Check(errors, name, actionNames);

                if (Actions?.Count == 0)
                    Actions = null;

                break;

            case AppComponentTypes.Kv:
                if (Key == null || !AppDefinition.KeyRegex().IsMatch(Key))
                    errors.Add($"{name}: Name the key of the value.");

                if (Namespace != null && !AppDefinition.NamespaceRegex().IsMatch(Namespace))
                    errors.Add($"{name}: The namespace is lower-case letters, digits, '.', '-' and '_'.");

                break;
        }

        // Settings of other types are not kept.
        if (Type is not (AppComponentTypes.Form or AppComponentTypes.Button or AppComponentTypes.Runs or AppComponentTypes.Code))
            WorkflowId = JobId = null;

        if (Type is not (AppComponentTypes.Form or AppComponentTypes.Button))
            Label = Confirm = null;

        if (Type is not (AppComponentTypes.Form or AppComponentTypes.Button or AppComponentTypes.Code) || (Type == AppComponentTypes.Code && WorkflowId == null && JobId == null))
        {
            WaitForResult = null;
            TimeoutSeconds = null;
        }

        if (Type != AppComponentTypes.Button)
            Input = null;

        if (Type is not (AppComponentTypes.Table or AppComponentTypes.Chart or AppComponentTypes.Code))
            Source = null;

        if (Type != AppComponentTypes.Table)
            Columns = null;

        if (Type != AppComponentTypes.Chart)
        {
            ChartType = XField = null;
            YFields = null;
        }

        if (Type != AppComponentTypes.Kv)
            Namespace = Key = null;

        if (Type is not (AppComponentTypes.Text or AppComponentTypes.Kv))
            Text = null;

        if (Type != AppComponentTypes.Text)
            Variant = null;

        if (Type != AppComponentTypes.Runs)
            Limit = null;

        if (Type != AppComponentTypes.Code)
        {
            Code = null;
            Actions = null;
        }

        if (WaitForResult != true)
            WaitForResult = null;
    }

    private static string Clean(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void Length(List<string> errors, string name, string value, string field, int max)
    {
        if (value?.Length > max)
            errors.Add($"{name}: The {field} is at most {max} characters.");
    }
}

/// <summary>Where a table or a chart reads its rows.</summary>
public sealed class AppDataSource
{
    /// <summary>lastRun, component, kv or tool.</summary>
    public string Kind { get; set; }

    /// <summary>tool: one of <see cref="AppToolSources.Allowed"/>.</summary>
    public string Tool { get; set; }

    /// <summary>tool: its arguments, a JSON object, fixed when the source was saved.</summary>
    public string Arguments { get; set; }

    /// <summary>lastRun: the workflow; or <see cref="JobId"/>.</summary>
    public Guid? WorkflowId { get; set; }

    /// <summary>lastRun: the job; or <see cref="WorkflowId"/>.</summary>
    public Guid? JobId { get; set; }

    /// <summary>component: the form or button of the page.</summary>
    public string ComponentId { get; set; }

    /// <summary>kv: the namespace; default when empty.</summary>
    public string Namespace { get; set; }

    /// <summary>kv: the key.</summary>
    public string Key { get; set; }

    internal void Check(List<string> errors, string name)
    {
        Kind = string.IsNullOrWhiteSpace(Kind) ? null : Kind.Trim();
        ComponentId = string.IsNullOrWhiteSpace(ComponentId) ? null : ComponentId.Trim();
        Namespace = string.IsNullOrWhiteSpace(Namespace) ? null : Namespace.Trim();
        Key = string.IsNullOrWhiteSpace(Key) ? null : Key.Trim();
        Tool = string.IsNullOrWhiteSpace(Tool) ? null : Tool.Trim();
        Arguments = string.IsNullOrWhiteSpace(Arguments) ? null : Arguments.Trim();

        if (Kind != AppSourceKinds.Tool)
            Tool = Arguments = null;

        switch (Kind)
        {
            case AppSourceKinds.LastRun:
                if (WorkflowId == Guid.Empty)
                    WorkflowId = null;

                if (JobId == Guid.Empty)
                    JobId = null;

                if ((WorkflowId == null) == (JobId == null))
                    errors.Add($"{name}: Choose the workflow or the job whose latest run it shows, one of them.");

                ComponentId = Namespace = Key = null;
                break;

            case AppSourceKinds.Component:
                WorkflowId = JobId = null;
                Namespace = Key = null;
                break;

            case AppSourceKinds.Kv:
                if (Key == null || !AppDefinition.KeyRegex().IsMatch(Key))
                    errors.Add($"{name}: Name the key of the value.");

                if (Namespace != null && !AppDefinition.NamespaceRegex().IsMatch(Namespace))
                    errors.Add($"{name}: The namespace is lower-case letters, digits, '.', '-' and '_'.");

                WorkflowId = JobId = null;
                ComponentId = null;
                break;

            case AppSourceKinds.Tool:
                if (Tool == null || !AppToolSources.Allowed.Contains(Tool))
                    errors.Add($"{name}: The data comes from one of the tools {string.Join(", ", AppToolSources.Allowed.Order(StringComparer.Ordinal))}.");

                if (Arguments?.Length > AppToolSources.MaxArgumentsLength)
                    errors.Add($"{name}: The arguments are at most {AppToolSources.MaxArgumentsLength} characters.");
                else if (Arguments != null && !IsObject(Arguments))
                    errors.Add($"{name}: The arguments are a JSON object.");

                WorkflowId = JobId = null;
                ComponentId = Namespace = Key = null;
                break;

            default:
                errors.Add($"{name}: The data comes from lastRun, component, kv or tool.");
                break;
        }
    }

    private static bool IsObject(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);

            return document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}

/// <summary>
/// Who may open a published app and where it may be embedded. Stored as JSON in <c>FulowApp.Settings</c>.
/// </summary>
public sealed partial class AppSettings
{
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    /// <summary>Names of the roles that may open an app whose access is by role.</summary>
    public List<string> Roles { get; set; } = [];

    /// <summary>Sites that may embed the app in a frame, such as https://example.com. Empty: any site.</summary>
    public List<string> AllowedOrigins { get; set; } = [];

    /// <summary>Reads stored settings.</summary>
    public static AppSettings Read(string json) => string.IsNullOrWhiteSpace(json) ? new AppSettings() : JsonSerializer.Deserialize<AppSettings>(json, _jsonOptions) ?? new AppSettings();

    /// <summary>The settings as stored.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, _jsonOptions);

    /// <summary>Cleans and checks the settings.</summary>
    public AppSettings Check(List<string> errors)
    {
        Roles = [.. (Roles ?? []).Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => r.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];
        AllowedOrigins = [.. (AllowedOrigins ?? []).Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => o.Trim().TrimEnd('/').ToLowerInvariant()).Distinct()];

        if (Roles.Count > 50 || Roles.Any(r => r.Length > 100))
            errors.Add("roles: At most 50 role names.");

        if (AllowedOrigins.Count > 20 || AllowedOrigins.Any(o => !OriginRegex().IsMatch(o)))
            errors.Add("allowedOrigins: At most 20 origins such as https://example.com, without a path.");

        return this;
    }

    [GeneratedRegex(@"^https?://[a-z0-9.-]+(:\d{1,5})?$")]
    private static partial Regex OriginRegex();
}
