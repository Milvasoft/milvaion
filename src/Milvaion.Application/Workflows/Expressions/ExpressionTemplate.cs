using Milvaion.Application.Interfaces.Secrets;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows.Expressions;

/// <summary>
/// A text with <c>{{ … }}</c> expressions.
/// </summary>
/// <remarks>
/// <para>A template that is exactly one expression evaluates to that expression's value with its JSON type. Otherwise the
/// results are put into the text.</para>
/// <para><c>{{secret:name}}</c> is not an expression: it stays in the text as it is and is resolved at dispatch.</para>
/// </remarks>
public sealed class ExpressionTemplate
{
    /// <summary>
    /// Longest accepted template.
    /// </summary>
    public const int MaxLength = 64 * 1024;

    /// <summary>
    /// Evaluation steps one template may take.
    /// </summary>
    public const int MaxSteps = 10_000;

    /// <summary>
    /// Largest result, in bytes.
    /// </summary>
    public const int MaxResultBytes = 1024 * 1024;

    // A literal text (string) or an expression (ExpressionNode), in order.
    private readonly List<object> _parts = [];
    private readonly HashSet<(string Key, string Field)> _stepReferences = [];
    private readonly HashSet<string> _secrets = new(StringComparer.Ordinal);

    private ExpressionTemplate()
    {
    }

    /// <summary>
    /// Keys of the steps the template refers to.
    /// </summary>
    public IReadOnlyCollection<string> StepKeys => [.. _stepReferences.Select(r => r.Key).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// The steps the template refers to, with the field it reads: <c>result</c>, <c>status</c> or <c>error</c>.
    /// </summary>
    public IReadOnlyCollection<(string Key, string Field)> StepReferences => _stepReferences;

    /// <summary>
    /// Whether the template is exactly one expression, so that it evaluates to that expression's value.
    /// </summary>
    public bool IsSingleExpression => _parts is [ExpressionNode];

    /// <summary>
    /// Whether the template holds any expression. Secret references do not count.
    /// </summary>
    public bool HasExpressions => _parts.Any(p => p is ExpressionNode);

    /// <summary>
    /// The parsed expressions, in order.
    /// </summary>
    internal IEnumerable<ExpressionNode> Nodes => _parts.OfType<ExpressionNode>();

    /// <summary>
    /// Parses a template.
    /// </summary>
    /// <exception cref="ExpressionException">An expression in it is malformed.</exception>
    public static ExpressionTemplate Parse(string template)
    {
        template ??= string.Empty;

        if (template.Length > MaxLength)
            throw new ExpressionException($"The template is longer than {MaxLength} characters.", 0);

        var result = new ExpressionTemplate();
        var literalStart = 0;
        var position = 0;

        while (true)
        {
            var open = template.IndexOf("{{", position, StringComparison.Ordinal);

            if (open < 0)
                break;

            var secret = SecretReferences.Pattern.Match(template, open);

            if (secret.Success && secret.Index == open)
            {
                result._secrets.Add(secret.Groups["ref"].Value);
                position = open + secret.Length;
                continue;
            }

            if (open > literalStart)
                result._parts.Add(template[literalStart..open]);

            result._parts.Add(ExpressionParser.Parse(template, open + 2, result._stepReferences, out position));
            literalStart = position;
        }

        if (literalStart < template.Length)
            result._parts.Add(template[literalStart..]);

        return result;
    }

    /// <summary>
    /// Evaluates the template.
    /// </summary>
    /// <param name="context">Object with <c>input</c>, <c>steps</c> (by key, each with <c>result</c>, <c>status</c> and <c>error</c>), <c>run</c> and, inside a ForEach, <c>item</c> and <c>index</c>.</param>
    /// <param name="now">What <c>now()</c> returns. Null means the current time.</param>
    /// <returns>The value; null for a JSON null.</returns>
    /// <exception cref="ExpressionException">The template cannot be evaluated.</exception>
    public JsonNode Evaluate(JsonElement context, DateTimeOffset? now = null)
    {
        var evaluator = new ExpressionEvaluator(context, now ?? DateTimeOffset.UtcNow);

        try
        {
            var value = _parts is [ExpressionNode single]
                ? evaluator.Evaluate(single)
                : evaluator.Concat(_parts.Select(p => p is ExpressionNode node ? evaluator.Evaluate(node) : p), 0);

            var text = value is string s ? evaluator.CheckedText(s, 0) : evaluator.Serialize(value, 0);

            // Secret references are resolved after evaluation. Data must not be able to bring in one the author did not write.
            if (SecretReferences.Find(text).Any(r => !_secrets.Contains(r)))
                throw new ExpressionException("The result contains a secret reference that is not written in the template.", 0);

            return value is string ? JsonValue.Create(text) : JsonNode.Parse(text);
        }
        catch (InvalidOperationException)
        {
            // System.Text.Json: a text in the context with half of a surrogate pair.
            throw new ExpressionException("The data contains text that is not valid Unicode.", 0);
        }
    }
}
