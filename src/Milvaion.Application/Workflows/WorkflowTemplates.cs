using Milvaion.Application.Workflows.Expressions;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// Expressions in the <c>Input</c> and <c>Config</c> of a step.
/// </summary>
public static class WorkflowTemplates
{
    private static readonly JsonDocumentOptions _documentOptions = new() { AllowDuplicateProperties = false };

    /// <summary>
    /// The templates in all texts of a JSON value, with where they are.
    /// </summary>
    /// <param name="node">Value to look through.</param>
    /// <param name="path">Where the value is, for messages.</param>
    /// <exception cref="FormatException">A template is malformed. The message says where.</exception>
    public static List<(string Path, ExpressionTemplate Template)> Find(JsonNode node, string path)
    {
        switch (node)
        {
            case JsonObject obj:
                return [.. obj.SelectMany(p => Find(p.Value, $"{path}.{p.Key}"))];

            case JsonArray array:
                return [.. array.SelectMany((item, i) => Find(item, $"{path}[{i}]"))];

            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                return [(path, Parse(value.GetValue<string>(), path))];

            default:
                return [];
        }
    }

    /// <summary>
    /// The value with every template in it evaluated. Property names are kept as they are.
    /// </summary>
    /// <param name="node">Value to evaluate.</param>
    /// <param name="path">Where the value is, for messages.</param>
    /// <param name="context">Data of the run.</param>
    /// <param name="now">What <c>now()</c> returns.</param>
    /// <exception cref="FormatException">A template is malformed or cannot be evaluated. The message says where.</exception>
    public static JsonNode Evaluate(JsonNode node, string path, WorkflowExpressionContext context, DateTimeOffset now)
    {
        switch (node)
        {
            case JsonObject obj:
                var evaluatedObject = new JsonObject();

                foreach (var (key, value) in obj)
                    evaluatedObject[key] = Evaluate(value, $"{path}.{key}", context, now);

                return evaluatedObject;

            case JsonArray array:
                var evaluatedArray = new JsonArray();

                for (var i = 0; i < array.Count; i++)
                    evaluatedArray.Add(Evaluate(array[i], $"{path}[{i}]", context, now));

                return evaluatedArray;

            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                return Evaluate(Parse(value.GetValue<string>(), path), path, context, now);

            default:
                return node?.DeepClone();
        }
    }

    /// <summary>
    /// The value of one template.
    /// </summary>
    /// <exception cref="FormatException">The template cannot be evaluated. The message says where.</exception>
    public static JsonNode Evaluate(ExpressionTemplate template, string path, WorkflowExpressionContext context, DateTimeOffset now)
    {
        try
        {
            return template.Evaluate(context.For(template), now);
        }
        catch (ExpressionException ex)
        {
            throw new FormatException($"{path}: {ex.Message}");
        }
    }

    /// <summary>
    /// Evaluates a step's input and merges it over the job's data. Objects are merged; everything else is replaced.
    /// </summary>
    /// <exception cref="FormatException">The input or the job data is not a JSON object, or the input cannot be evaluated.</exception>
    public static string ApplyInput(string jobData, JsonNode input, WorkflowExpressionContext context, DateTimeOffset now)
    {
        if (input == null)
            return jobData;

        if (input is not JsonObject)
            throw new FormatException("Input: It must be a JSON object.");

        var evaluated = (JsonObject)Evaluate(input, "Input", context, now);

        if (Encoding.UTF8.GetByteCount(evaluated.ToJsonString()) > ExpressionTemplate.MaxResultBytes)
            throw new FormatException("Input: It is larger than 1 MB.");

        if (evaluated.Count == 0)
            return jobData;

        var target = ParseJobData(jobData);

        Merge(target, evaluated);

        return target.ToJsonString();
    }

    /// <summary>
    /// Parses one template.
    /// </summary>
    /// <exception cref="FormatException">The template is malformed. The message says where.</exception>
    public static ExpressionTemplate Parse(string text, string path)
    {
        try
        {
            return ExpressionTemplate.Parse(text);
        }
        catch (ExpressionException ex)
        {
            throw new FormatException($"{path}: {ex.Message}");
        }
    }

    /// <summary>
    /// Merges data over the job's data the way a step's input is merged: objects are merged, everything else is replaced.
    /// Nothing in the data is evaluated.
    /// </summary>
    /// <exception cref="FormatException">The job data is not a JSON object.</exception>
    public static string MergeData(string jobData, JsonObject data)
    {
        if (data == null || data.Count == 0)
            return jobData;

        var target = ParseJobData(jobData);

        Merge(target, data);

        return target.ToJsonString();
    }

    private static void Merge(JsonObject target, JsonObject source)
    {
        foreach (var (key, value) in source)
        {
            if (value is JsonObject sourceObject && target[key] is JsonObject targetObject)
                Merge(targetObject, sourceObject);
            else
                target[key] = value?.DeepClone();
        }
    }

    private static JsonObject ParseJobData(string jobData)
    {
        if (string.IsNullOrWhiteSpace(jobData))
            return [];

        try
        {
            if (JsonNode.Parse(jobData, documentOptions: _documentOptions) is JsonObject obj)
                return obj;
        }
        catch (JsonException)
        {
            // Reported below.
        }

        throw new FormatException("Input: It cannot be applied, because the job data is not a JSON object.");
    }
}
