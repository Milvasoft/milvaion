using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows.WorkflowTriggers;

/// <summary>
/// How a form lays out the fields of the workflow's input schema: steps shown one after another, sections in a step,
/// columns in a section. Fields of the schema the layout does not place are shown after the placed ones, in the last
/// step, so a field added to the schema later is never lost.
/// </summary>
public sealed class FormLayout
{
    /// <summary>Most steps.</summary>
    public const int MaxSteps = 10;

    /// <summary>Most sections in all.</summary>
    public const int MaxSections = 40;

    /// <summary>Most fields in all.</summary>
    public const int MaxFields = 200;

    /// <summary>Most columns of a section.</summary>
    public const int MaxColumns = 4;

    /// <summary>Largest file a file field takes when it sets none, in MB.</summary>
    public const int DefaultMaxFileMb = 10;

    /// <summary>Largest file a file field may allow, in MB.</summary>
    public const int MaxFileMb = 100;

    /// <summary>The steps; one without a title for a form on a single page.</summary>
    public List<FormStep> Steps { get; set; } = [];

    /// <summary>Every placed field, in order.</summary>
    public IEnumerable<FormLayoutField> AllFields() => (Steps ?? []).SelectMany(s => s.Sections ?? []).SelectMany(s => s.Fields ?? []);

    /// <summary>A placed field by name.</summary>
    public FormLayoutField Find(string name) => AllFields().FirstOrDefault(f => f.Name == name);

    /// <summary>
    /// Cleans and checks a layout. Returns it, or null when it is empty.
    /// </summary>
    public static FormLayout Check(FormLayout layout, List<string> errors)
    {
        layout.Steps = [.. (layout.Steps ?? []).Where(s => s != null)];

        if (layout.Steps.Count == 0)
            return null;

        if (layout.Steps.Count > MaxSteps)
            errors.Add($"layout: At most {MaxSteps} steps.");

        var sections = 0;
        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var step in layout.Steps)
        {
            step.Title = Clean(step.Title);
            step.Description = Clean(step.Description);
            step.Sections = [.. (step.Sections ?? []).Where(s => s != null)];
            Length(errors, step.Title, "layout step title", 200);
            Length(errors, step.Description, "layout step description", 1000);

            if (step.Sections.Count == 0)
                errors.Add("layout: Every step needs a section.");

            foreach (var section in step.Sections)
            {
                sections++;
                section.Title = Clean(section.Title);
                section.Description = Clean(section.Description);
                section.Fields = [.. (section.Fields ?? []).Where(f => f != null)];
                Length(errors, section.Title, "layout section title", 200);
                Length(errors, section.Description, "layout section description", 1000);

                if (section.Columns is < 1 or > MaxColumns)
                    errors.Add($"layout: A section has 1 to {MaxColumns} columns.");

                foreach (var field in section.Fields)
                {
                    field.Name = Clean(field.Name);
                    field.Accept = Clean(field.Accept);
                    field.Control = Clean(field.Control)?.ToLowerInvariant();

                    if (field.Name == null || field.Name.Length > 100)
                    {
                        errors.Add("layout: Every field names a property of the input schema, at most 100 characters.");
                        continue;
                    }

                    if (!names.Add(field.Name))
                        errors.Add($"layout: The field '{field.Name}' is placed twice.");

                    if (field.Span < 1 || field.Span > Math.Max(1, section.Columns))
                        errors.Add($"layout: The field '{field.Name}' spans 1 to {section.Columns} columns.");

                    if (field.Control is not (null or "file"))
                        errors.Add($"layout: The control of '{field.Name}' is not known; leave it empty, or use 'file'.");

                    if (!field.IsFile)
                    {
                        field.Accept = null;
                        field.MaxSizeMb = null;
                    }
                    else if (field.MaxSizeMb is < 1 or > MaxFileMb)
                    {
                        errors.Add($"layout: A file of '{field.Name}' is 1 to {MaxFileMb} MB.");
                    }

                    Length(errors, field.Accept, $"layout accept of '{field.Name}'", 200);
                }
            }
        }

        if (sections > MaxSections)
            errors.Add($"layout: At most {MaxSections} sections.");

        if (names.Count > MaxFields)
            errors.Add($"layout: At most {MaxFields} fields.");

        foreach (var field in layout.AllFields().Where(f => f.ShowWhen != null))
        {
            var condition = field.ShowWhen;

            condition.Field = Clean(condition.Field);
            condition.Op = Clean(condition.Op)?.ToLowerInvariant() ?? FormCondition.Is;

            if (condition.Field == null || condition.Field == field.Name || !names.Contains(condition.Field))
                errors.Add($"layout: The condition of '{field.Name}' must name another field of the form.");

            if (!FormCondition.Ops.Contains(condition.Op))
                errors.Add($"layout: The condition of '{field.Name}' is one of {string.Join(", ", FormCondition.Ops)}.");

            if (condition.Op is FormCondition.Filled or FormCondition.Empty)
                condition.Value = null;
        }

        return layout;
    }

    private static string Clean(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void Length(List<string> errors, string value, string name, int max)
    {
        if (value?.Length > max)
            errors.Add($"{name}: At most {max} characters.");
    }
}

/// <summary>A step of a form: its sections are shown together, with Back and Next between steps.</summary>
public sealed class FormStep
{
    /// <summary>Heading of the step.</summary>
    public string Title { get; set; }

    /// <summary>Text under the heading.</summary>
    public string Description { get; set; }

    /// <summary>The sections.</summary>
    public List<FormSection> Sections { get; set; } = [];
}

/// <summary>A group of fields under a heading, in columns.</summary>
public sealed class FormSection
{
    /// <summary>Heading of the section.</summary>
    public string Title { get; set; }

    /// <summary>Text under the heading.</summary>
    public string Description { get; set; }

    /// <summary>Columns, 1 to 4. On a narrow screen every field takes the whole row.</summary>
    public int Columns { get; set; } = 1;

    /// <summary>The fields, in order.</summary>
    public List<FormLayoutField> Fields { get; set; } = [];
}

/// <summary>A field placed in a section.</summary>
public sealed class FormLayoutField
{
    /// <summary>Name of the property of the input schema.</summary>
    public string Name { get; set; }

    /// <summary>Columns the field takes.</summary>
    public int Span { get; set; } = 1;

    /// <summary>
    /// <c>file</c>: the visitor uploads a file, and the field's value is its <c>milvaion://</c> ref. Empty: the control
    /// the schema's type gives.
    /// </summary>
    public string Control { get; set; }

    /// <summary>File field: the types the picker offers, as in an HTML accept attribute (<c>.pdf,image/*</c>).</summary>
    public string Accept { get; set; }

    /// <summary>File field: the largest file, in MB. Default 10.</summary>
    public int? MaxSizeMb { get; set; }

    /// <summary>Shown only when this holds. A hidden field is not sent.</summary>
    public FormCondition ShowWhen { get; set; }

    /// <summary>Whether the visitor uploads a file.</summary>
    public bool IsFile => Control == "file";

    /// <summary>Largest file in bytes.</summary>
    public long MaxFileBytes => (MaxSizeMb ?? FormLayout.DefaultMaxFileMb) * 1024L * 1024L;
}

/// <summary>When a field is shown: another field's answer compared with a value.</summary>
public sealed class FormCondition
{
    /// <summary>The answer is the value.</summary>
    public const string Is = "equals";

    /// <summary>The answer is not the value.</summary>
    public const string IsNot = "notequals";

    /// <summary>The field is answered.</summary>
    public const string Filled = "filled";

    /// <summary>The field is not answered.</summary>
    public const string Empty = "empty";

    /// <summary>The comparisons.</summary>
    public static readonly string[] Ops = [Is, IsNot, Filled, Empty];

    /// <summary>The field whose answer is compared.</summary>
    public string Field { get; set; }

    /// <summary>equals, notEquals, filled or empty.</summary>
    public string Op { get; set; } = Is;

    /// <summary>The value an answer is compared with.</summary>
    public JsonNode Value { get; set; }

    /// <summary>
    /// Whether the condition holds for the answers. A field that is not answered is empty; false counts as an answer.
    /// Values are compared as text, so 3 equals "3", as the form shows them.
    /// </summary>
    public bool IsMet(JsonObject answers)
    {
        answers.TryGetPropertyValue(Field ?? string.Empty, out var answer);

        var filled = answer switch
        {
            null => false,
            JsonValue v when v.TryGetValue<string>(out var text) => text.Length > 0,
            JsonArray a => a.Count > 0,
            _ => true,
        };

        return (Op ?? Is) switch
        {
            Filled => filled,
            Empty => !filled,
            IsNot => !Same(answer, Value),
            _ => Same(answer, Value),
        };
    }

    private static bool Same(JsonNode answer, JsonNode value) => string.Equals(AsText(answer), AsText(value), StringComparison.Ordinal);

    private static string AsText(JsonNode node) => node switch
    {
        null => string.Empty,
        JsonValue v when v.TryGetValue<string>(out var text) => text,
        _ => node.ToJsonString(),
    };
}
