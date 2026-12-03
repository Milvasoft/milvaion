using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Importing.Sources;

/// <summary>
/// What n8n expressions of one node can see: what <c>$json</c> is, and the nodes before it.
/// </summary>
/// <param name="Json">What <c>$json</c> becomes, for example <c>steps.fetch.result</c> or <c>input</c>; null when the node has no input.</param>
/// <param name="JsonIsWebhook">Whether <c>$json</c> is the request of a webhook trigger, whose body is the run input.</param>
/// <param name="Nodes">Nodes before this one by n8n name: what their output becomes, and whether it is a webhook request.</param>
public sealed record N8nScope(string Json, bool JsonIsWebhook, IReadOnlyDictionary<string, (string Root, bool IsWebhook)> Nodes);

/// <summary>
/// Translates n8n expressions (<c>={{ $json.total }}</c>, <c>$node["X"].json.id</c>, <c>$('X').item.json.id</c>) into
/// Milvaion expressions. Only references, literals and operators are translated; JavaScript beyond that (method calls,
/// functions, Luxon) is flagged, never run.
/// </summary>
public static partial class N8nExpressions
{
    /// <summary>
    /// Translates a parameter value. A text that starts with '=' is an n8n expression template; anything else is a
    /// literal and stays as it is.
    /// </summary>
    /// <returns>The value, and what could not be translated. When something could not, the value is a readable TODO text.</returns>
    public static (JsonNode Value, List<string> Problems) Translate(JsonNode value, N8nScope scope)
    {
        var problems = new List<string>();

        switch (value)
        {
            case JsonValue when value.Text() is { } text && text.StartsWith('='):
                return (TranslateTemplate(text[1..], scope, problems), problems);

            case JsonObject obj:
                var copy = new JsonObject();

                foreach (var (key, child) in obj)
                {
                    var (translated, childProblems) = Translate(child, scope);
                    copy[key] = translated;
                    problems.AddRange(childProblems);
                }

                return (copy, problems);

            case JsonArray array:
                var list = new JsonArray();

                foreach (var child in array)
                {
                    var (translated, childProblems) = Translate(child, scope);
                    list.Add(translated);
                    problems.AddRange(childProblems);
                }

                return (list, problems);

            default:
                return (value?.DeepClone(), problems);
        }
    }

    /// <summary>
    /// Translates the inside of one <c>{{ }}</c>, for conditions. Null when it cannot be translated.
    /// </summary>
    public static string TranslateCode(string code, N8nScope scope, List<string> problems)
    {
        var translated = Code(code, scope, out var problem);

        if (problem != null)
            problems.Add(problem);

        return translated;
    }

    /// <summary>
    /// A value as an expression operand: an expression template becomes its code, a literal becomes a literal.
    /// </summary>
    public static string Operand(JsonNode value, N8nScope scope, List<string> problems)
    {
        if (value is JsonValue && value.Text() is { } text && text.StartsWith('='))
        {
            var template = text[1..].Trim();
            var match = SingleBlock().Match(template);

            if (match.Success)
                return TranslateCode(match.Groups["code"].Value, scope, problems);

            // Text around expressions: compare the joined text.
            var parts = new List<string>();
            var last = 0;

            foreach (Match block in Block().Matches(template))
            {
                if (block.Index > last)
                    parts.Add(Quote(template[last..block.Index]));

                var code = TranslateCode(block.Groups["code"].Value, scope, problems);

                if (code == null)
                    return null;

                parts.Add($"toString({code})");
                last = block.Index + block.Length;
            }

            if (last < template.Length)
                parts.Add(Quote(template[last..]));

            return parts.Count == 0 ? "''" : string.Join(" + ", parts);
        }

        return value switch
        {
            null => "null",
            JsonValue v when v.GetValueKind() == System.Text.Json.JsonValueKind.String => Quote(v.GetValue<string>()),
            JsonValue v => v.ToJsonString(),
            _ => Quote(value.ToJsonString())
        };
    }

    /// <summary>
    /// A text as an expression string literal.
    /// </summary>
    public static string Quote(string text) => "'" + text.Replace("\\", "\\\\").Replace("'", "\\'") + "'";

    private static JsonNode TranslateTemplate(string template, N8nScope scope, List<string> problems)
    {
        var trimmed = template.Trim();
        var single = SingleBlock().Match(trimmed);

        if (single.Success)
        {
            var code = Code(single.Groups["code"].Value, scope, out var problem);

            if (problem != null)
            {
                problems.Add(problem);
                return Todo(template);
            }

            return $"{{{{ {code} }}}}";
        }

        var builder = new StringBuilder();
        var last = 0;
        var failed = false;

        foreach (Match block in Block().Matches(template))
        {
            builder.Append(template, last, block.Index - last);

            var code = Code(block.Groups["code"].Value, scope, out var problem);

            if (problem != null)
            {
                problems.Add(problem);
                failed = true;
            }

            builder.Append("{{ ").Append(code).Append(" }}");
            last = block.Index + block.Length;
        }

        builder.Append(template, last, template.Length - last);

        return failed ? Todo(template) : builder.ToString();
    }

    private static string Todo(string template) => "TODO n8n expression: " + template.Replace("{{", "(").Replace("}}", ")").Trim();

    private static string Code(string code, N8nScope scope, out string problem)
    {
        problem = null;
        var original = code.Trim();
        var text = original;

        string Root(string name, out bool webhook)
        {
            webhook = false;

            if (scope.Nodes.TryGetValue(name, out var node))
            {
                webhook = node.IsWebhook;
                return node.Root;
            }

            return null;
        }

        string unknownNode = null;
        string webhookPart = null;

        // Node references first, so that "$json" inside them is not touched.
        text = NodeReference().Replace(text, m =>
        {
            var root = Root(m.Groups["name"].Value, out var webhook);

            if (root == null)
            {
                unknownNode ??= m.Groups["name"].Value;
                return m.Value;
            }

            return Webhook(root, webhook, m.Groups["rest"].Value, ref webhookPart);
        });

        text = JsonReference().Replace(text, m =>
        {
            if (scope.Json == null)
            {
                unknownNode ??= "$json";
                return m.Value;
            }

            return Webhook(scope.Json, scope.JsonIsWebhook, m.Groups["rest"].Value, ref webhookPart);
        });

        text = text.Replace("$now", "now()").Replace("$execution.id", "run.id");
        text = StrictEquals().Replace(text, m => m.Value[..2]);
        text = text.Replace("?.", ".");

        if (unknownNode != null)
            problem = unknownNode == "$json" ? $"'{original}' reads $json, but the node has no input in Milvaion." : $"'{original}' reads the node '{unknownNode}', which does not run before this step.";
        else if (webhookPart != null)
            problem = $"'{original}' reads the webhook's {webhookPart}; only the request body becomes the run input.";
        else if (text.Contains('$') || text.Contains("=>") || text.Contains('`') || NewOrFunction().IsMatch(text))
            problem = $"'{original}' uses JavaScript that Milvaion expressions do not have. Rewrite it with Milvaion's functions.";
        else if (MethodCall().IsMatch(text))
            problem = $"'{original}' calls JavaScript methods. Rewrite it with Milvaion's functions (length, lower, upper, trim, replace, split, join, contains, …).";

        return text.Trim();
    }

    private static string Webhook(string root, bool webhook, string rest, ref string webhookPart)
    {
        if (!webhook)
            return root + rest;

        var part = WebhookPart().Match(rest);

        if (part.Success)
        {
            if (part.Groups["part"].Value == "body")
                return root + rest[part.Length..];

            webhookPart ??= part.Groups["part"].Value;
        }

        return root + rest;
    }

    [GeneratedRegex(@"^\{\{(?<code>(?:(?!\}\}).)*)\}\}$", RegexOptions.Singleline)]
    private static partial Regex SingleBlock();

    [GeneratedRegex(@"\{\{(?<code>(?:(?!\}\}).)*)\}\}", RegexOptions.Singleline)]
    private static partial Regex Block();

    // $('Name').item.json, $('Name').first().json, $node["Name"].json, $items("Name")[0].json
    [GeneratedRegex(@"(?:\$\(\s*(?<q>['""])(?<name>.+?)\k<q>\s*\)\s*\.\s*(?:item|first\(\s*\)|last\(\s*\)|all\(\s*\)\s*\[\s*0\s*\])|\$node\s*\[\s*(?<q2>['""])(?<name>.+?)\k<q2>\s*\]|\$items\(\s*(?<q3>['""])(?<name>.+?)\k<q3>\s*\)\s*\[\s*0\s*\])\s*\.\s*json(?<rest>(?:\??\.[A-Za-z_][A-Za-z0-9_]*|\[[^\]]+\])*)")]
    private static partial Regex NodeReference();

    // $json, $input.item.json, $input.first().json
    [GeneratedRegex(@"(?:\$json|\$input\s*\.\s*(?:item|first\(\s*\)|last\(\s*\))\s*\.\s*json)(?<rest>(?:\??\.[A-Za-z_][A-Za-z0-9_]*|\[[^\]]+\])*)")]
    private static partial Regex JsonReference();

    [GeneratedRegex(@"^\.(?<part>body|query|headers|params)\b")]
    private static partial Regex WebhookPart();

    [GeneratedRegex(@"(===|!==)")]
    private static partial Regex StrictEquals();

    [GeneratedRegex(@"\bnew\s+[A-Z]|\bfunction\b|\bDateTime\b|\bMath\.|\bJSON\.|\bObject\.")]
    private static partial Regex NewOrFunction();

    [GeneratedRegex(@"\.\s*[A-Za-z_][A-Za-z0-9_]*\s*\(")]
    private static partial Regex MethodCall();
}
