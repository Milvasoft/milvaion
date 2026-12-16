using Milvaion.Application.Features.Apps;
using Milvaion.Application.Features.Workflows.WorkflowTriggers;
using Milvaion.Application.Workflows;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Milvaion.Application.Features.Ai.Drafting;

/// <summary>
/// What the model answered, split into its explanation and the draft, with the problems the validators found in the draft.
/// The draft is never applied here: the user sees it with its problems and decides.
/// </summary>
public sealed partial record AiDraftOutput
{
    /// <summary>The longest explanation kept.</summary>
    public const int MaxExplanationLength = 3_000;

    private static readonly JsonSerializerOptions _indented = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>What the model says the draft does.</summary>
    public string Explanation { get; init; }

    /// <summary>The draft: YAML of a workflow, or JSON of a form or an app page. Null when the answer holds none.</summary>
    public string Content { get; init; }

    /// <summary>What keeps the draft from being applied.</summary>
    public List<string> Errors { get; init; } = [];

    /// <summary>
    /// Splits an answer and checks its draft.
    /// </summary>
    public static AiDraftOutput Parse(string text, AiDraftKind kind)
    {
        text = (text ?? string.Empty).ReplaceLineEndings("\n");

        var yaml = kind is AiDraftKind.Workflow or AiDraftKind.Fix;
        var (explanation, content) = Split(text, yaml);

        explanation = explanation.Length > MaxExplanationLength ? explanation[..MaxExplanationLength] + "…" : explanation;

        if (string.IsNullOrWhiteSpace(content))
            return new AiDraftOutput { Explanation = explanation, Errors = ["The answer holds no draft."] };

        var errors = new List<string>();

        content = kind switch
        {
            AiDraftKind.Form => CheckForm(content, errors),
            AiDraftKind.App => CheckApp(content, errors),
            _ => CheckWorkflow(content, errors)
        };

        return new AiDraftOutput { Explanation = explanation, Content = content, Errors = errors };
    }

    /// <summary>
    /// The text before the draft, and the draft: the last fenced block in the expected language, else the last fenced
    /// block, else the text from where a draft starts.
    /// </summary>
    internal static (string Explanation, string Content) Split(string text, bool yaml)
    {
        var blocks = FenceRegex().Matches(text).ToList();
        var expected = blocks.LastOrDefault(b => yaml ? b.Groups["lang"].Value.ToLowerInvariant() is "yaml" or "yml" : b.Groups["lang"].Value.ToLowerInvariant() == "json")
                       ?? blocks.LastOrDefault();

        if (expected != null)
            return (text[..expected.Index].Trim(), expected.Groups["body"].Value.Trim('\n'));

        // Unfenced: the draft starts at its first key or brace.
        var start = yaml ? text.IndexOf("apiVersion:", StringComparison.Ordinal) : text.IndexOf('{');

        if (start < 0)
            return (text.Trim(), null);

        if (!yaml)
        {
            var end = text.LastIndexOf('}');

            return end > start ? (text[..start].Trim(), text[start..(end + 1)]) : (text.Trim(), null);
        }

        return (text[..start].Trim(), text[start..].TrimEnd());
    }

    /// <summary>
    /// The shape every workflow draft has; the rest is checked where it is turned into steps, by the editor and the
    /// workflow validators, like a YAML the user writes.
    /// </summary>
    private static string CheckWorkflow(string content, List<string> errors)
    {
        var stream = new YamlStream();

        try
        {
            stream.Load(new StringReader(content));
        }
        catch (YamlException ex)
        {
            errors.Add($"Line {ex.Start.Line}: {ex.InnerException?.Message ?? ex.Message}");

            return content;
        }

        if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode root)
        {
            errors.Add("The draft must be one YAML document with apiVersion, kind, metadata and spec.");

            return content;
        }

        if (Scalar(root, "apiVersion") != "milvaion/v1")
            errors.Add("apiVersion must be milvaion/v1.");

        if (Scalar(root, "kind") != "Workflow")
            errors.Add("kind must be Workflow.");

        if (Child(root, "spec") is not YamlMappingNode spec)
            errors.Add("spec is required.");
        else if (Child(spec, "steps") is not YamlSequenceNode { Children.Count: > 0 })
            errors.Add("spec.steps must list at least one step.");

        return content;
    }

    private static YamlNode Child(YamlMappingNode node, string name) => node.Children.FirstOrDefault(c => c.Key is YamlScalarNode key && key.Value == name).Value;

    private static string Scalar(YamlMappingNode node, string name) => (Child(node, name) as YamlScalarNode)?.Value;

    /// <summary>
    /// The input schema and the layout, through the checks a form trigger and a workflow apply. Returns the cleaned form.
    /// </summary>
    private static string CheckForm(string content, List<string> errors)
    {
        if (ReadObject(content, errors) is not { } form)
            return content;

        var schema = form["inputSchema"] as JsonObject;

        if (schema == null)
            errors.Add("inputSchema must be a JSON Schema object.");
        else
            errors.AddRange(WorkflowInputSchema.CheckSchema(schema));

        FormLayout layout = null;

        try
        {
            layout = form["layout"]?.Deserialize<FormLayout>(_indented);
        }
        catch (JsonException ex)
        {
            errors.Add($"layout: {ex.Message}");
        }

        if (layout != null)
        {
            layout = FormLayout.Check(layout, errors);

            var properties = (schema?["properties"] as JsonObject)?.Select(p => p.Key).ToHashSet(StringComparer.Ordinal) ?? [];

            foreach (var field in layout?.AllFields() ?? [])
            {
                if (field.Name != null && !properties.Contains(field.Name))
                    errors.Add($"layout: The field '{field.Name}' is not a property of the input schema.");
            }
        }

        var cleaned = new JsonObject
        {
            ["inputSchema"] = schema?.DeepClone(),
            ["layout"] = layout == null ? null : LayoutNode(layout)
        };

        return cleaned.ToJsonString(_indented);
    }

    /// <summary>
    /// The layout as the form designer keeps it, without what is worked out from it.
    /// </summary>
    private static JsonNode LayoutNode(FormLayout layout)
    {
        var node = JsonSerializer.SerializeToNode(layout, _indented);

        foreach (var field in node["steps"]!.AsArray().SelectMany(s => s["sections"]!.AsArray()).SelectMany(s => s["fields"]!.AsArray()).OfType<JsonObject>())
        {
            field.Remove("isFile");
            field.Remove("maxFileBytes");
        }

        return node;
    }

    /// <summary>
    /// The components, through the checks an app applies when it is saved. The workflows they name are checked by the
    /// caller, against the project. Returns the cleaned page.
    /// </summary>
    private static string CheckApp(string content, List<string> errors)
    {
        if (ReadObject(content, errors) is not { } page)
            return content;

        var definition = AppDefinition.Parse(page, out var found);

        errors.AddRange(found);

        return definition == null ? page.ToJsonString(_indented) : definition.ToNode().ToJsonString(_indented);
    }

    private static JsonObject ReadObject(string content, List<string> errors)
    {
        try
        {
            if (JsonNode.Parse(content) is JsonObject value)
                return value;

            errors.Add("The draft must be a JSON object.");
        }
        catch (JsonException ex)
        {
            errors.Add($"The draft is not valid JSON: {ex.Message}");
        }

        return null;
    }

    [GeneratedRegex("```[ \\t]*(?<lang>[A-Za-z]*)[^\\n]*\\n(?<body>.*?)\\n[ \\t]*```", RegexOptions.Singleline)]
    private static partial Regex FenceRegex();
}
