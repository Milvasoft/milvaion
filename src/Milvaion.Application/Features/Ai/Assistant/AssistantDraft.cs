using Milvaion.Application.Dtos.AiAssistantDtos;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Ai.Assistant;

/// <summary>
/// What a call would change, field by field, for the user to compare. It informs; the arguments decide.
/// </summary>
public static class AssistantDraft
{
    // Not worth comparing: where a step is drawn.
    private static readonly string[] _ignored = ["positionX", "positionY"];

    private static readonly string[] _stepFields = ["tempId", "key", "stepName", "nodeType", "jobId", "config", "input", "policy", "delaySeconds", "order"];
    private static readonly string[] _edgeFields = ["sourceTempId", "sourcePort", "targetTempId", "targetPort", "label", "order", "edgeConfigJson"];

    private static readonly Dictionary<string, string> _renamed = new(StringComparer.OrdinalIgnoreCase) { ["id"] = "tempId", ["sourceStepId"] = "sourceTempId", ["targetStepId"] = "targetTempId" };

    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// The read-only tool and the argument that give the present state of what <paramref name="toolName"/> changes. Null when
    /// it creates something, or is not shown as a draft.
    /// </summary>
    public static (string Tool, string IdArgument)? ReaderFor(string toolName) => toolName switch
    {
        "update_job" or "set_job_active" => ("get_job", "jobId"),
        "update_workflow" or "update_workflow_step" or "set_workflow_active" => ("get_workflow", "workflowId"),
        _ => null
    };

    /// <summary>
    /// Whether the call is shown as a draft.
    /// </summary>
    public static bool IsDraft(string toolName) => toolName is "create_job" or "create_workflow" || ReaderFor(toolName) != null;

    /// <summary>
    /// The changes of a call.
    /// </summary>
    /// <param name="toolName">The tool.</param>
    /// <param name="arguments">Its arguments.</param>
    /// <param name="current">The present state, or null when something is created.</param>
    public static List<AssistantChangeDto> Build(string toolName, string arguments, string current)
    {
        var before = current == null ? null : JsonNode.Parse(current) as JsonObject;
        var idArgument = ReaderFor(toolName)?.IdArgument;
        var changes = new List<AssistantChangeDto>();

        if (toolName == "update_workflow_step")
            return StepChanges(arguments, before);

        foreach (var (name, value) in (JsonObject)JsonNode.Parse(arguments)!)
        {
            if (string.Equals(name, idArgument, StringComparison.OrdinalIgnoreCase))
                continue;

            var old = Show(name, Find(before, name));
            var @new = Show(name, value);

            // An argument that is left out or null changes nothing in an update.
            if (old == @new || (before != null && value == null))
                continue;

            changes.Add(new AssistantChangeDto { Field = name, Before = old, After = @new });
        }

        return changes;
    }

    /// <summary>
    /// The changes of one step: its fields as stored against what they become, input and config merged as the tool merges them.
    /// </summary>
    private static List<AssistantChangeDto> StepChanges(string arguments, JsonObject workflow)
    {
        var call = (JsonObject)JsonNode.Parse(arguments)!;
        var key = Find(call, "stepKey")?.GetValue<string>();
        var step = (Find(workflow, "steps") as JsonArray)?.OfType<JsonObject>().FirstOrDefault(s => Find(s, "key")?.GetValue<string>() == key);
        var changes = new List<AssistantChangeDto>();

        foreach (var (name, value) in call)
        {
            if (value == null || name.Equals("workflowId", StringComparison.OrdinalIgnoreCase) || name.Equals("stepKey", StringComparison.OrdinalIgnoreCase))
                continue;

            var stored = Find(step, name);
            var merged = name.Equals("input", StringComparison.OrdinalIgnoreCase) || name.Equals("config", StringComparison.OrdinalIgnoreCase)
                ? Workflows.UpdateWorkflow.WorkflowStepPatch.Merge(stored, value)
                : value;

            var old = Show(name, stored);
            var @new = Show(name, merged);

            if (old != @new)
                changes.Add(new AssistantChangeDto { Field = $"{key}.{name}", Before = old, After = @new });
        }

        return changes;
    }

    private static JsonNode Find(JsonObject node, string name) => node?.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value;

    private static string Show(string name, JsonNode value)
    {
        if (value == null)
            return null;

        if (string.Equals(name, "steps", StringComparison.OrdinalIgnoreCase))
            return List(value, _stepFields);

        if (string.Equals(name, "edges", StringComparison.OrdinalIgnoreCase))
            return List(value, _edgeFields);

        if (value is JsonValue text && text.TryGetValue<string>(out var content))
        {
            // Job data is JSON in a string: shown as JSON, line by line.
            try
            {
                return JsonNode.Parse(content) is JsonObject or JsonArray ? JsonNode.Parse(content)!.ToJsonString(_indented) : content;
            }
            catch (JsonException)
            {
                return content;
            }
        }

        return value.ToJsonString(_indented);
    }

    /// <summary>
    /// Steps or edges in one shape and order for both sides, so that a field the new definition leaves out shows as removed.
    /// </summary>
    private static string List(JsonNode value, string[] fields)
    {
        if (value is not JsonArray items)
            return value.ToJsonString(_indented);

        var shown = new JsonArray();

        foreach (var item in items)
        {
            if (item is not JsonObject source)
            {
                shown.Add(item?.DeepClone());

                continue;
            }

            var known = new Dictionary<string, JsonNode>(StringComparer.OrdinalIgnoreCase);

            foreach (var (key, node) in source)
                known[_renamed.GetValueOrDefault(key, key)] = node;

            var target = new JsonObject();

            foreach (var field in fields)
            {
                if (known.Remove(field, out var node) && node != null && !(field == "delaySeconds" && node.ToJsonString() == "0"))
                    target[field] = node.DeepClone();
            }

            // Anything else the call brings is shown too; what only the stored definition has (names, worker) is not.
            if (fields == _stepFields && source.ContainsKey("jobDisplayName"))
                known.Clear();

            foreach (var (key, node) in known.Where(k => k.Value != null && !_ignored.Contains(k.Key, StringComparer.OrdinalIgnoreCase)))
                target[key] = node.DeepClone();

            shown.Add(target);
        }

        return shown.ToJsonString(_indented);
    }
}
