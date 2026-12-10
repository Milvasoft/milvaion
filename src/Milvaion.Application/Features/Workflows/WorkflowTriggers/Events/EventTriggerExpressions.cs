using Milvaion.Application.Workflows.Expressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;

/// <summary>
/// The expressions of event triggers. They are the expressions of workflow conditions, and read the event as <c>input</c>.
/// </summary>
public static class EventTriggerExpressions
{
    /// <summary>
    /// Checks a condition: exactly one <c>{{ … }}</c> expression that does not read steps.
    /// </summary>
    public static void ValidateCondition(string condition, string path, List<string> errors) => ValidateValue(condition, path, errors);

    /// <summary>
    /// Checks an expression whose value is used: exactly one <c>{{ … }}</c> expression that does not read steps.
    /// </summary>
    public static void ValidateValue(string expression, string path, List<string> errors)
    {
        try
        {
            var template = ExpressionTemplate.Parse(expression.Trim());

            if (!template.IsSingleExpression)
                errors.Add($"{path}: It must be exactly one {{{{ ... }}}} expression.");
            else if (template.StepReferences.Count > 0)
                errors.Add($"{path}: A trigger has no steps; read the event as input.");
        }
        catch (ExpressionException ex)
        {
            errors.Add($"{path}: {ex.Message}");
        }
    }

    /// <summary>
    /// Checks the expressions in the texts of an input template.
    /// </summary>
    public static void ValidateTemplate(JsonNode template, string path, List<string> errors)
    {
        switch (template)
        {
            case JsonObject obj:
                foreach (var (key, value) in obj)
                    ValidateTemplate(value, $"{path}.{key}", errors);
                break;

            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                    ValidateTemplate(array[i], $"{path}[{i}]", errors);
                break;

            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                try
                {
                    if (ExpressionTemplate.Parse(value.GetValue<string>()).StepReferences.Count > 0)
                        errors.Add($"{path}: A trigger has no steps; read the event as input.");
                }
                catch (ExpressionException ex)
                {
                    errors.Add($"{path}: {ex.Message}");
                }

                break;
        }
    }

    /// <summary>
    /// Whether the condition is true for the event. No condition is true.
    /// </summary>
    /// <exception cref="FormatException">The condition cannot be evaluated, or does not give true or false.</exception>
    public static bool IsTrue(string condition, JsonNode @event, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(condition))
            return true;

        return Evaluate(condition, @event, now, "condition")?.GetValueKind() switch
        {
            null or JsonValueKind.False => false,
            JsonValueKind.True => true,
            _ => throw new FormatException("condition: The expression gave a value that is not true or false."),
        };
    }

    /// <summary>
    /// The value of an expression over the event, as JSON text; null for a JSON null.
    /// </summary>
    /// <exception cref="FormatException">The expression cannot be evaluated.</exception>
    public static string ValueOf(string expression, JsonNode @event, DateTimeOffset now, string path)
        => Evaluate(expression, @event, now, path)?.ToJsonString();

    /// <summary>
    /// The input of the run: the template with its expressions evaluated, or the event when there is no template.
    /// </summary>
    /// <exception cref="FormatException">An expression of the template cannot be evaluated.</exception>
    public static JsonNode BuildInput(JsonObject template, JsonNode @event, DateTimeOffset now)
    {
        if (template == null)
            return @event?.DeepClone();

        var context = Context(@event);

        return EvaluateNode(template, "inputTemplate", context, now);
    }

    /// <summary>
    /// The key of an event in <see cref="WorkflowTriggerFiring.Key"/>: the text itself when it is short, a hash otherwise.
    /// </summary>
    public static string Key(string prefix, string value)
    {
        var key = $"{prefix}:{value}";

        return key.Length <= 200 ? key : $"{prefix}#{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)))}";
    }

    private static JsonNode Evaluate(string expression, JsonNode @event, DateTimeOffset now, string path)
    {
        try
        {
            return ExpressionTemplate.Parse(expression.Trim()).Evaluate(Context(@event), now);
        }
        catch (ExpressionException ex)
        {
            throw new FormatException($"{path}: {ex.Message}");
        }
    }

    private static JsonNode EvaluateNode(JsonNode node, string path, JsonElement context, DateTimeOffset now)
    {
        switch (node)
        {
            case JsonObject obj:
                var result = new JsonObject();

                foreach (var (key, value) in obj)
                    result[key] = EvaluateNode(value, $"{path}.{key}", context, now);

                return result;

            case JsonArray array:
                var list = new JsonArray();

                for (var i = 0; i < array.Count; i++)
                    list.Add(EvaluateNode(array[i], $"{path}[{i}]", context, now));

                return list;

            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                try
                {
                    return ExpressionTemplate.Parse(value.GetValue<string>()).Evaluate(context, now);
                }
                catch (ExpressionException ex)
                {
                    throw new FormatException($"{path}: {ex.Message}");
                }

            default:
                return node?.DeepClone();
        }
    }

    private static JsonElement Context(JsonNode @event)
    {
        var context = new JsonObject { ["input"] = @event?.DeepClone() };

        return JsonSerializer.SerializeToElement(context);
    }
}
