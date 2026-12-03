using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Importing.Sources;

/// <summary>
/// What Kestra expressions of one task can read.
/// </summary>
/// <param name="Outputs">Tasks by Kestra id: their step key and how their outputs map (http, sql, command, other).</param>
/// <param name="Variables">The flow's <c>variables</c>, put in as text.</param>
/// <param name="FlowId">The flow id.</param>
/// <param name="Namespace">The flow namespace.</param>
/// <param name="InLoop">Whether <c>taskrun.value</c> is the item of a ForEach.</param>
public sealed record KestraScope(IReadOnlyDictionary<string, (string Key, string Kind)> Outputs, IReadOnlyDictionary<string, string> Variables, string FlowId, string Namespace, bool InLoop);

/// <summary>
/// Translates Kestra (Pebble) expressions: <c>{{ inputs.x }}</c>, <c>{{ outputs.task.body }}</c>,
/// <c>{{ secret('NAME') }}</c>, <c>{{ execution.id }}</c>, and the filters default, upper, lower, trim, length and json.
/// Anything else (jq, date, functions, macros) is flagged, never evaluated.
/// </summary>
public static partial class KestraExpressions
{
    /// <summary>
    /// Translates every text in a value.
    /// </summary>
    public static JsonNode Translate(JsonNode value, KestraScope scope, ImportSecrets secrets, string itemKey, List<string> problems)
    {
        switch (value)
        {
            case JsonValue when value.Text() is { } text && value.GetValueKind() == System.Text.Json.JsonValueKind.String:
                return Template(text, scope, secrets, itemKey, problems);
            case JsonObject obj:
                var copy = new JsonObject();

                foreach (var (key, child) in obj)
                    copy[key] = Translate(child, scope, secrets, itemKey, problems);

                return copy;
            case JsonArray array:
                return new JsonArray([.. array.Select(child => Translate(child, scope, secrets, itemKey, problems))]);
            default:
                return value?.DeepClone();
        }
    }

    /// <summary>
    /// Translates one text with <c>{{ }}</c> blocks.
    /// </summary>
    public static string Template(string text, KestraScope scope, ImportSecrets secrets, string itemKey, List<string> problems)
    {
        if (!text.Contains("{{", StringComparison.Ordinal) && !text.Contains("{%", StringComparison.Ordinal))
            return text;

        if (text.Contains("{%", StringComparison.Ordinal))
        {
            problems.Add($"'{ImportParsing.Shorten(text, 120)}' uses Pebble tags ({{% %}}), which Milvaion expressions do not have.");
            return Todo(text);
        }

        var failed = false;

        var result = Block().Replace(text, m =>
        {
            var code = m.Groups["code"].Value.Trim();
            var secret = Secret().Match(code);

            if (secret.Success)
                return secrets.Named(secret.Groups["name"].Value, $"the Kestra secret '{secret.Groups["name"].Value}'", itemKey);

            if (WholeVariable().Match(code) is { Success: true } variable && scope.Variables.TryGetValue(variable.Groups["name"].Value, out var literal) && literal?.Contains("{{", StringComparison.Ordinal) != true)
                return literal;

            var translated = Code(code, scope, out var problem);

            if (problem != null)
            {
                problems.Add(problem);
                failed = true;
                return m.Value;
            }

            return $"{{{{ {translated} }}}}";
        });

        return failed ? Todo(text) : result;
    }

    /// <summary>
    /// Translates the inside of a block, for conditions and lists. Null when it cannot be translated.
    /// </summary>
    public static string Code(string code, KestraScope scope, List<string> problems)
    {
        var translated = Code(code, scope, out var problem);

        if (problem != null)
            problems.Add(problem);

        return problem == null ? translated : null;
    }

    private static string Todo(string text) => "TODO Kestra expression: " + text.Replace("{{", "(").Replace("}}", ")").Replace("{%", "(").Replace("%}", ")");

    private static string Code(string code, KestraScope scope, out string problem)
    {
        problem = null;

        var parts = SplitFilters(code);
        var expression = Operand(parts[0].Trim(), scope, ref problem);

        foreach (var filter in parts.Skip(1).Select(f => f.Trim()))
        {
            var match = Filter().Match(filter);
            var name = match.Success ? match.Groups["name"].Value : filter;
            var argument = match.Groups["arg"].Value.Trim();

            expression = name switch
            {
                "default" => $"default({expression}, {Operand(argument, scope, ref problem)})",
                "upper" or "lower" or "trim" or "length" => $"{name}({expression})",
                "json" or "toJson" => $"toJson({expression})",
                "first" or "last" or "keys" or "values" => $"{name}({expression})",
                "number" => $"toNumber({expression})",
                _ => Fail(ref problem, $"'{code}' uses the Pebble filter '{name}', which Milvaion expressions do not have.", expression)
            };
        }

        return problem == null ? expression : code;
    }

    private static string Fail(ref string problem, string message, string expression)
    {
        problem ??= message;
        return expression;
    }

    private static string Operand(string code, KestraScope scope, ref string problem)
    {
        var text = code;
        string local = null;

        text = Output().Replace(text, m =>
        {
            var task = m.Groups["task"].Value;
            var rest = m.Groups["rest"].Value;

            if (!scope.Outputs.TryGetValue(task, out var target))
            {
                local ??= $"'{code}' reads the outputs of '{task}', which is not a task before this one.";
                return m.Value;
            }

            var property = Property().Match(rest);
            var name = property.Success ? property.Groups["name"].Value : null;
            var after = property.Success ? rest[property.Length..] : rest;
            var root = $"steps.{target.Key}.result";

            switch (target.Kind)
            {
                case "http" when name == "body":
                    return root + after;
                case "sql" when name == "rows":
                    return $"{root}.data{after}";
                case "sql" when name == "row":
                    return $"{root}.data[0]{after}";
                case "sql" when name == "size":
                    return $"{root}.rowCount{after}";
                case "command" when name == "exitCode":
                    return $"{root}.exitCode{after}";
                default:
                    local ??= $"'{code}' reads the output '{name}' of '{task}', which has another shape in Milvaion. Check {root}.";
                    return root + rest;
            }
        });

        text = Inputs().Replace(text, m => "input" + m.Groups["rest"].Value);
        text = text.Replace("execution.id", "run.id").Replace("execution.startDate", "run.startedAt");
        text = text.Replace("flow.id", ImportedText(scope.FlowId)).Replace("flow.namespace", ImportedText(scope.Namespace));

        text = Variable().Replace(text, m => scope.Variables.TryGetValue(m.Groups["name"].Value, out var value) ? ImportedText(value) : m.Value);

        if (scope.InLoop)
            text = text.Replace("taskrun.value", "input.value");

        text = Word().Replace(text, m => m.Value switch
        {
            "and" => "&&",
            "or" => "||",
            "not" => "!",
            _ => m.Value
        });

        text = text.Replace(" ~ ", " + ").Replace(" is not null", " != null").Replace(" is null", " == null").Replace(" is defined", " != null");

        if (local != null)
            problem ??= local;
        else if (Unknown().Match(text) is { Success: true } unknown)
            problem ??= $"'{code}' reads '{unknown.Value}', which has no Milvaion equivalent.";

        return text;
    }

    private static string ImportedText(string value) => "'" + (value ?? string.Empty).Replace("\\", "\\\\").Replace("'", "\\'") + "'";

    private static List<string> SplitFilters(string code)
    {
        var parts = new List<string>();
        var current = new StringBuilder();
        char? quote = null;
        var depth = 0;

        for (var i = 0; i < code.Length; i++)
        {
            var c = code[i];

            if (quote != null)
            {
                if (c == quote)
                    quote = null;

                current.Append(c);
                continue;
            }

            switch (c)
            {
                case '\'' or '"':
                    quote = c;
                    current.Append(c);
                    break;
                case '(':
                    depth++;
                    current.Append(c);
                    break;
                case ')':
                    depth--;
                    current.Append(c);
                    break;
                case '|' when depth == 0 && (i + 1 >= code.Length || code[i + 1] != '|') && (i == 0 || code[i - 1] != '|'):
                    parts.Add(current.ToString());
                    current.Clear();
                    break;
                default:
                    current.Append(c);
                    break;
            }
        }

        parts.Add(current.ToString());

        return parts;
    }

    [GeneratedRegex(@"\{\{(?<code>(?:(?!\}\}).)*)\}\}", RegexOptions.Singleline)]
    private static partial Regex Block();

    [GeneratedRegex(@"^secret\(\s*['""](?<name>[^'""]+)['""]\s*\)$")]
    private static partial Regex Secret();

    [GeneratedRegex(@"^(?<name>[A-Za-z_]+)\s*(\((?<arg>.*)\))?$", RegexOptions.Singleline)]
    private static partial Regex Filter();

    [GeneratedRegex(@"\boutputs\.(?<task>[A-Za-z0-9_-]+)(?<rest>(?:\.[A-Za-z_][A-Za-z0-9_]*|\[[^\]]+\])*)")]
    private static partial Regex Output();

    [GeneratedRegex(@"^\.(?<name>[A-Za-z_][A-Za-z0-9_]*)")]
    private static partial Regex Property();

    [GeneratedRegex(@"\binputs(?<rest>(?:\.[A-Za-z_][A-Za-z0-9_]*|\[[^\]]+\])*)")]
    private static partial Regex Inputs();

    [GeneratedRegex(@"\bvars\.(?<name>[A-Za-z_][A-Za-z0-9_]*)")]
    private static partial Regex Variable();

    [GeneratedRegex(@"^vars\.(?<name>[A-Za-z_][A-Za-z0-9_]*)$")]
    private static partial Regex WholeVariable();

    [GeneratedRegex(@"\b(and|or|not)\b")]
    private static partial Regex Word();

    [GeneratedRegex(@"\b(trigger|taskrun|parent|labels|vars|outputs|execution|flow|task|workerGroup|kv|read|jq|render|printContext|currentEachOutput|tasksWithState|errorLogs|range|dateAdd|date|block|parents)\b[.(]?")]
    private static partial Regex Unknown();
}
