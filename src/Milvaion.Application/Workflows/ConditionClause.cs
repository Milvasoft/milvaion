using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// One clause of a condition expression: <c>[stepId:](@status | $.field) operator value</c>.
/// </summary>
/// <param name="StepRef">The step id in front of the clause, or null when the clause covers all parents.</param>
/// <param name="FieldPath">Path into the step result, or null when the clause checks the step status.</param>
/// <param name="Operator">Comparison operator.</param>
/// <param name="Value">Compared value, without its quotes.</param>
public sealed record ConditionClause(string StepRef, string FieldPath, string Operator, string Value)
{
    // Two character operators first, or ">=" would be read as ">".
    private static readonly string[] _operators = ["==", "!=", ">=", "<=", ">", "<"];

    /// <summary>
    /// Whether the clause checks a step's status rather than a field of its result.
    /// </summary>
    public bool ChecksStatus => FieldPath == null;

    /// <summary>
    /// Parses a clause.
    /// </summary>
    /// <exception cref="FormatException">The clause is malformed.</exception>
    public static ConditionClause Parse(string clause)
    {
        var text = clause.Trim();
        string stepRef = null;

        if (!text.StartsWith('@') && !text.StartsWith('$'))
        {
            var colonIndex = text.IndexOf(':');

            if (colonIndex <= 0)
                throw new FormatException($"'{clause}' must start with @status or $.field, optionally after a step id and a colon.");

            stepRef = text[..colonIndex].Trim();
            text = text[(colonIndex + 1)..].TrimStart();
        }

        var operatorIndex = text.IndexOfAny(['=', '!', '<', '>']);
        var op = operatorIndex < 0 ? null : _operators.FirstOrDefault(o => string.CompareOrdinal(text, operatorIndex, o, 0, o.Length) == 0);

        if (op == null)
            throw new FormatException($"'{clause}' has no valid operator. Use ==, !=, >, <, >= or <=.");

        var subject = text[..operatorIndex].Trim();
        var value = Unquote(text[(operatorIndex + op.Length)..].Trim(), clause);

        if (subject == "@status")
        {
            if (op is not ("==" or "!="))
                throw new FormatException($"'{clause}': @status supports only == and !=.");

            if (!Enum.GetNames<WorkflowStepStatus>().Contains(value, StringComparer.OrdinalIgnoreCase))
                throw new FormatException($"'{clause}': '{value}' is not a step status. Use one of {string.Join(", ", Enum.GetNames<WorkflowStepStatus>())}.");

            return new ConditionClause(stepRef, null, op, value);
        }

        if (!subject.StartsWith("$.") || !WorkflowJsonPath.IsValid(subject))
            throw new FormatException($"'{clause}' must compare @status or a $.field.");

        return new ConditionClause(stepRef, subject, op, value);
    }

    /// <summary>
    /// Whether a step status satisfies the clause.
    /// </summary>
    public bool MatchesStatus(WorkflowStepStatus? status)
        => string.Equals(status?.ToString(), Value, StringComparison.OrdinalIgnoreCase) == (Operator == "==");

    /// <summary>
    /// Whether a step result satisfies the clause. A missing field is different from every value and is neither smaller
    /// nor greater than any.
    /// </summary>
    /// <exception cref="FormatException">The result is not JSON, or an ordering operator met something that is not a number.</exception>
    public bool MatchesResult(string result)
    {
        JsonNode actualNode = null;

        if (!string.IsNullOrWhiteSpace(result))
        {
            try
            {
                WorkflowJsonPath.TryGetValue(JsonNode.Parse(result), FieldPath, out actualNode);
            }
            catch (JsonException)
            {
                throw new FormatException($"'{FieldPath}' cannot be read: the step result is not JSON.");
            }
        }

        var actual = actualNode?.ToString();

        if (Operator is "==" or "!=")
            return string.Equals(actual, Value, StringComparison.OrdinalIgnoreCase) == (Operator == "==");

        if (actual == null)
            return false;

        var left = ToNumber(actual);
        var right = ToNumber(Value);

        return Operator switch
        {
            ">" => left > right,
            "<" => left < right,
            ">=" => left >= right,
            _ => left <= right,
        };
    }

    private double ToNumber(string text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : throw new FormatException($"'{FieldPath} {Operator} {Value}' needs numbers, but '{text}' is not one.");

    private static string Unquote(string value, string clause)
    {
        if (value.Length == 0)
            throw new FormatException($"'{clause}' has no value to compare with.");

        if (value[0] is not ('\'' or '"'))
        {
            if (value.IndexOfAny(['\'', '"', ' ']) >= 0)
                throw new FormatException($"'{clause}': quote the value.");

            return value;
        }

        if (value.Length < 2 || value.IndexOf(value[0], 1) != value.Length - 1)
            throw new FormatException($"'{clause}' has unexpected text after its value.");

        return value[1..^1];
    }
}
