using Milvaion.Application.Workflows.Expressions;
using System.Buffers;
using System.Globalization;
using System.Text.Json;

namespace Milvaion.Application.Workflows;

/// <summary>
/// What an expression can read of a step.
/// </summary>
/// <param name="Status">Step status.</param>
/// <param name="Result">What the step returned: JSON, or any other text.</param>
/// <param name="Error">Why it failed.</param>
public sealed record WorkflowStepData(WorkflowStepStatus? Status, string Result = null, string Error = null);

/// <summary>
/// The data expressions of a run are evaluated against.
/// </summary>
/// <param name="runId">Id of the run.</param>
/// <param name="startedAt">When the run started.</param>
/// <param name="steps">Data of a step by its key; null for a key that does not exist.</param>
/// <param name="input">Input of the run as JSON; null when it has none.</param>
public sealed class WorkflowExpressionContext(Guid runId, DateTime? startedAt, Func<string, WorkflowStepData> steps, string input = null)
{
    private readonly Guid _runId = runId;
    private readonly DateTime? _startedAt = startedAt;
    private readonly Func<string, WorkflowStepData> _steps = steps;
    private readonly string _input = input;
    private string _item;
    private int? _index;

    /// <summary>
    /// The same context with an item of a ForEach: expressions read it as <c>item</c>, and its position (from 0) as <c>index</c>.
    /// </summary>
    /// <param name="item">The item as JSON.</param>
    /// <param name="index">Its position in the list, from 0.</param>
    public WorkflowExpressionContext WithItem(string item, int index) => new(_runId, _startedAt, _steps, _input) { _item = item, _index = index };

    /// <summary>
    /// The context for a template, with the steps it refers to.
    /// </summary>
    public JsonElement For(ExpressionTemplate template) => Build(template.StepKeys, template);

    /// <summary>
    /// The context with the given steps: what a Transform node reads as its document.
    /// </summary>
    public JsonElement For(IEnumerable<string> stepKeys) => Build(stepKeys, null);

    private JsonElement Build(IEnumerable<string> stepKeys, ExpressionTemplate template)
    {
        var buffer = new ArrayBufferWriter<byte>();

        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();

            if (!string.IsNullOrWhiteSpace(_input))
            {
                writer.WritePropertyName("input");
                writer.WriteRawValue(_input);
            }

            if (_index is int index)
            {
                writer.WritePropertyName("item");
                writer.WriteRawValue(_item ?? "null");
                writer.WriteNumber("index", index);
            }

            writer.WriteStartObject("run");
            writer.WriteString("id", _runId.ToString());

            if (_startedAt is DateTime startedAt)
                writer.WriteString("startedAt", startedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));

            writer.WriteEndObject();
            writer.WriteStartObject("steps");

            foreach (var key in stepKeys.Distinct(StringComparer.Ordinal))
            {
                if (_steps(key) is not WorkflowStepData step)
                    continue;

                writer.WriteStartObject(key);
                writer.WriteString("status", step.Status?.ToString());
                writer.WriteString("error", step.Error);
                writer.WritePropertyName("result");

                if (string.IsNullOrWhiteSpace(step.Result))
                    writer.WriteNullValue();
                else if (IsJson(step.Result))
                    writer.WriteRawValue(step.Result, skipInputValidation: true);
                else
                    writer.WriteStringValue(step.Result);

                writer.WriteEndObject();
            }

            writer.WriteEndObject();

            // Values of the key/value store the template reads with kv(), loaded before the evaluation.
            if (template != null && KvExpressions.Current is { } kv && KvExpressions.Keys(template) is { Count: > 0 } kvKeys)
            {
                writer.WriteStartObject("kv");

                foreach (var (ns, key) in kvKeys)
                {
                    if (kv(ns, key) is string value)
                    {
                        writer.WritePropertyName(KvExpressions.Name(ns, key));
                        writer.WriteRawValue(value, skipInputValidation: true);
                    }
                }

                writer.WriteEndObject();
            }

            writer.WriteEndObject();
        }

        using var document = JsonDocument.Parse(buffer.WrittenMemory);

        return document.RootElement.Clone();
    }

    private static bool IsJson(string text)
    {
        try
        {
            // Leaves room for the levels around the result.
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 60 });

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
