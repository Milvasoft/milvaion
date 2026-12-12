using Jsonata.Net.Native;
using Jsonata.Net.Native.Json;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// Limits of a Transform node.
/// </summary>
/// <param name="MaxExpressionLength">Longest expression, in characters.</param>
/// <param name="MaxInputBytes">Largest document it reads.</param>
/// <param name="MaxOutputBytes">Largest result it may give.</param>
/// <param name="Timeout">How long an evaluation may take.</param>
/// <param name="MaxDepth">Deepest nesting of function calls.</param>
public sealed record WorkflowTransformLimits(int MaxExpressionLength, int MaxInputBytes, int MaxOutputBytes, TimeSpan Timeout, int MaxDepth)
{
    /// <summary>
    /// The limits the engine and the preview use.
    /// </summary>
    public static WorkflowTransformLimits Default { get; } = new(16 * 1024, 4 * 1024 * 1024, 1024 * 1024, TimeSpan.FromSeconds(2), 200);
}

/// <summary>
/// Transform nodes: they map what earlier steps returned to a new result with a JSONata expression, inside the engine.
/// </summary>
/// <remarks>
/// <para>
/// The configuration is <c>{ mode, expression }</c> for JSONata, which is the default mode. The Filter, Map and Aggregate
/// modes are for people who do not write JSONata; they are made into an expression, so every mode runs the same way:
/// </para>
/// <list type="bullet">
/// <item><c>filter</c>: <c>{ source, match: all|any, conditions: [ { field, operator, value } ] }</c> keeps the items of
/// the list at <c>source</c> that match.</item>
/// <item><c>map</c>: <c>{ source, fields: [ { name, path } ] }</c> makes every item into an object of the given fields.</item>
/// <item><c>aggregate</c>: <c>{ source, groupBy, aggregations: [ { name, function, field } ] }</c> sums, counts, averages
/// and so on, over the whole list or per group.</item>
/// </list>
/// <para>
/// The document an expression reads is what the other expressions of the run read: <c>input</c>, <c>run</c> and
/// <c>steps.&lt;key&gt;.result</c> (with <c>status</c> and <c>error</c>). A path such as <c>source</c> is a dotted path in it,
/// for example <c>steps.fetch.result.items</c>.
/// </para>
/// </remarks>
public static class WorkflowTransform
{
    /// <summary>JSONata mode, the default.</summary>
    public const string JsonataMode = "jsonata";

    /// <summary>Filter mode.</summary>
    public const string FilterMode = "filter";

    /// <summary>Map mode.</summary>
    public const string MapMode = "map";

    /// <summary>Aggregate mode.</summary>
    public const string AggregateMode = "aggregate";

    /// <summary>Operators of Filter conditions.</summary>
    public static readonly IReadOnlyList<string> Operators = ["eq", "ne", "gt", "gte", "lt", "lte", "contains", "startsWith", "exists", "notExists"];

    /// <summary>Functions of Aggregate.</summary>
    public static readonly IReadOnlyList<string> Functions = ["count", "sum", "avg", "min", "max", "first", "last", "list", "distinct"];

    private const int _maxItems = 50;

    /// <summary>
    /// The JSONata expression of a configuration.
    /// </summary>
    /// <exception cref="FormatException">The configuration is malformed or too long.</exception>
    public static string BuildExpression(JsonObject config, WorkflowTransformLimits limits = null)
    {
        limits ??= WorkflowTransformLimits.Default;

        var mode = ReadText(config?["mode"]) ?? JsonataMode;

        var expression = mode switch
        {
            JsonataMode => ReadText(config?["expression"]) is { } text && !string.IsNullOrWhiteSpace(text)
                ? text
                : throw new FormatException("Config.expression: A Transform needs a JSONata expression."),
            FilterMode => BuildFilter(config),
            MapMode => BuildMap(config),
            AggregateMode => BuildAggregate(config),
            _ => throw new FormatException("Config.mode: Use jsonata, filter, map or aggregate."),
        };

        if (expression.Length > limits.MaxExpressionLength)
            throw new FormatException($"Config.expression: Use at most {limits.MaxExpressionLength} characters.");

        return expression;
    }

    /// <summary>
    /// Checks a configuration: it must make an expression that parses.
    /// </summary>
    /// <exception cref="FormatException">It does not.</exception>
    public static void Validate(JsonObject config, WorkflowTransformLimits limits = null) => Compile(BuildExpression(config, limits));

    /// <summary>
    /// Evaluates a configuration against a document.
    /// </summary>
    /// <param name="config">Configuration of the node.</param>
    /// <param name="document">The document, as JSON.</param>
    /// <param name="limits">Limits; the default ones when null.</param>
    /// <returns>The result as JSON; <c>null</c> when the expression gave nothing.</returns>
    /// <exception cref="FormatException">The configuration is malformed, the evaluation failed or went over a limit.</exception>
    public static string Run(JsonObject config, string document, WorkflowTransformLimits limits = null)
    {
        limits ??= WorkflowTransformLimits.Default;

        return Evaluate(BuildExpression(config, limits), document, limits);
    }

    /// <summary>
    /// Evaluates a JSONata expression against a document.
    /// </summary>
    /// <returns>The result as JSON; <c>null</c> when the expression gave nothing.</returns>
    /// <exception cref="FormatException">The evaluation failed or went over a limit.</exception>
    public static string Evaluate(string expression, string document, WorkflowTransformLimits limits = null)
    {
        limits ??= WorkflowTransformLimits.Default;

        if (expression?.Length > limits.MaxExpressionLength)
            throw new FormatException($"Config.expression: Use at most {limits.MaxExpressionLength} characters.");

        if (document != null && Encoding.UTF8.GetByteCount(document) > limits.MaxInputBytes)
            throw new FormatException($"The data the transform reads is larger than {limits.MaxInputBytes / 1024} KB.");

        var query = Compile(expression);

        JToken data;

        try
        {
            data = string.IsNullOrWhiteSpace(document) ? JToken.Parse("{}") : ParseDocument(document);
        }
        catch (Exception ex) when (ex is JsonParseException or JsonataException or JsonException)
        {
            throw new FormatException($"The data the transform reads is not valid JSON: {ex.Message}");
        }

        var environment = new EvaluationEnvironment { MaxDepth = limits.MaxDepth, MaxTailRecursionIteration = 10_000 };

        // JSONata has no loops, only recursion, which the depth limits bound. The timeout is the last guard: the
        // evaluation cannot be stopped, but the node fails and the engine goes on.
        var evaluation = Task.Run(() => query.Eval(data, environment));

        try
        {
            if (!evaluation.Wait(limits.Timeout))
                throw new FormatException($"The transform took longer than {limits.Timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s.");
        }
        catch (AggregateException ex) when (ex.InnerException is JsonataException jsonata)
        {
            throw new FormatException($"The transform failed: {jsonata.Message}");
        }
        catch (AggregateException ex) when (ex.InnerException is not null)
        {
            throw new FormatException($"The transform failed: {ex.InnerException.Message}");
        }

        var result = evaluation.Result;

        if (result == null || result.Type == JTokenType.Undefined)
            return null;

        var text = result.ToFlatString();

        if (Encoding.UTF8.GetByteCount(text) > limits.MaxOutputBytes)
            throw new FormatException($"The result of the transform is larger than {limits.MaxOutputBytes / 1024} KB.");

        return text;
    }

    /// <summary>
    /// The document as JSONata data. Its parser reads an integer without a fraction or exponent as a 64-bit integer and
    /// fails on a larger one, which any step of the run may return (JavaScript writes 1e30 as 31 digits). Such numbers
    /// are read as floating-point numbers, as JSONata itself treats every number.
    /// </summary>
    private static JToken ParseDocument(string document)
    {
        try
        {
            return JToken.Parse(document);
        }
        catch (Exception ex) when (ex is JsonParseException or JsonataException)
        {
            var node = JsonNode.Parse(document);

            if (!WidenIntegers(node))
                throw;

            return JToken.Parse(node.ToJsonString(_relaxed));
        }
    }

    private static readonly JsonSerializerOptions _relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Replaces integers outside the 64-bit range with floating-point numbers; true when there were any.
    /// </summary>
    private static bool WidenIntegers(JsonNode node)
    {
        var changed = false;

        switch (node)
        {
            case JsonObject obj:
                foreach (var (name, child) in obj.ToList())
                {
                    if (Widen(child) is { } wide)
                    {
                        obj[name] = wide;
                        changed = true;
                    }
                    else
                        changed |= WidenIntegers(child);
                }

                break;

            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (Widen(array[i]) is { } wide)
                    {
                        array[i] = wide;
                        changed = true;
                    }
                    else
                        changed |= WidenIntegers(array[i]);
                }

                break;
        }

        return changed;

        static JsonNode Widen(JsonNode value)
        {
            if (value is not JsonValue number || number.GetValueKind() != JsonValueKind.Number)
                return null;

            var text = number.ToJsonString();

            if (text.AsSpan().IndexOfAny('.', 'e', 'E') >= 0 || long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
                return null;

            return JsonValue.Create(double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture));
        }
    }

    private static JsonataQuery Compile(string expression)
    {
        try
        {
            return new JsonataQuery(expression);
        }
        catch (JsonataException ex)
        {
            throw new FormatException($"Config.expression: {ex.Message}");
        }
    }

    #region Simple modes

    private static string BuildFilter(JsonObject config)
    {
        var source = Path(config?["source"], "Config.source", allowRoot: true);
        var conditions = Items(config?["conditions"], "Config.conditions", required: true);
        var match = ReadText(config?["match"]) ?? "all";

        if (match is not ("all" or "any"))
            throw new FormatException("Config.match: Use all or any.");

        var parts = new List<string>();

        for (var i = 0; i < conditions.Count; i++)
        {
            var path = $"Config.conditions[{i}]";
            var condition = conditions[i];
            var field = Path(condition["field"], $"{path}.field");
            var op = ReadText(condition["operator"]) ?? "eq";

            parts.Add(op switch
            {
                "eq" => $"{field} = {Literal(condition["value"])}",
                "ne" => $"{field} != {Literal(condition["value"])}",
                "gt" => $"{field} > {Literal(condition["value"])}",
                "gte" => $"{field} >= {Literal(condition["value"])}",
                "lt" => $"{field} < {Literal(condition["value"])}",
                "lte" => $"{field} <= {Literal(condition["value"])}",
                "contains" => $"$contains($string({field}), {StringLiteral(condition["value"])})",
                "startsWith" => $"$substring($string({field}), 0, {StringValue(condition["value"]).Length.ToString(CultureInfo.InvariantCulture)}) = {StringLiteral(condition["value"])}",
                "exists" => $"$exists({field})",
                "notExists" => $"$not($exists({field}))",
                _ => throw new FormatException($"{path}.operator: Use one of {string.Join(", ", Operators)}."),
            });
        }

        var joined = string.Join(match == "all" ? " and " : " or ", parts.Select(p => $"({p})"));

        return $"[{source}[{joined}]]";
    }

    private static string BuildMap(JsonObject config)
    {
        var source = Path(config?["source"], "Config.source", allowRoot: true);
        var fields = Items(config?["fields"], "Config.fields", required: true);
        var names = new HashSet<string>(StringComparer.Ordinal);
        var parts = new List<string>();

        for (var i = 0; i < fields.Count; i++)
        {
            var name = Name(fields[i]["name"], $"Config.fields[{i}].name", names);

            parts.Add($"{JsonSerializer.Serialize(name)}: {Path(fields[i]["path"], $"Config.fields[{i}].path")}");
        }

        return $"[{source}.{{{string.Join(", ", parts)}}}]";
    }

    private static string BuildAggregate(JsonObject config)
    {
        var source = Path(config?["source"], "Config.source", allowRoot: true);
        var aggregations = Items(config?["aggregations"], "Config.aggregations", required: true);
        var groupBy = config?["groupBy"] is JsonNode group && !string.IsNullOrWhiteSpace(ReadText(group)) ? Path(group, "Config.groupBy") : null;
        var names = new HashSet<string>(StringComparer.Ordinal);
        var items = groupBy == null ? "$src" : "$items";
        var parts = new List<string>();

        if (groupBy != null)
        {
            var groupName = LastSegment(ReadText(config["groupBy"]));

            names.Add(groupName);
            parts.Add($"{JsonSerializer.Serialize(groupName)}: $k");
        }

        for (var i = 0; i < aggregations.Count; i++)
        {
            var path = $"Config.aggregations[{i}]";
            var name = Name(aggregations[i]["name"], $"{path}.name", names);
            var function = ReadText(aggregations[i]["function"]) ?? "count";
            var field = aggregations[i]["field"] is JsonNode f && !string.IsNullOrWhiteSpace(ReadText(f)) ? Path(f, $"{path}.field") : null;

            if (field == null && function != "count")
                throw new FormatException($"{path}.field: {function} needs a field.");

            var values = field == null ? items : $"{items}.{field}";

            // Over no values: count and sum are 0, list and distinct empty, the others null, so every name is in the row.
            parts.Add($"{JsonSerializer.Serialize(name)}: " + function switch
            {
                "count" => $"$count({values})",
                "sum" => $"$sum([{values}])",
                "avg" => OrNull($"$average([{values}])"),
                "min" => OrNull($"$min([{values}])"),
                "max" => OrNull($"$max([{values}])"),
                "first" => OrNull($"($count({items}) > 0 ? {items}[0].{field})"),
                "last" => OrNull($"($count({items}) > 0 ? {items}[-1].{field})"),
                "list" => $"[{values}]",
                "distinct" => $"($count({values}) > 0 ? $distinct([{values}]) : [])",
                _ => throw new FormatException($"{path}.function: Use one of {string.Join(", ", Functions)}."),
            });
        }

        var row = $"{{{string.Join(", ", parts)}}}";

        if (groupBy == null)
            return $"($src := [{source}]; {row})";

        // Items without the group field, or with null in it, make one group whose value is null; $distinct alone would
        // leave them out.
        return $"($src := [{source}]; " +
               $"$keys := $filter($distinct($src.{groupBy}), function($v) {{ $v != null }}); " +
               $"$groups := [$keys.($k := $; $items := $src[{groupBy} = $k]; {row})]; " +
               $"$rest := $src[$not($exists({groupBy})) or {groupBy} = null]; " +
               $"$count($rest) > 0 ? $append($groups, [($k := null; $items := $rest; {row})]) : $groups)";

        static string OrNull(string expression) => $"($v := {expression}; $exists($v) ? $v : null)";
    }

    private static List<JsonObject> Items(JsonNode node, string path, bool required)
    {
        if (node is not JsonArray array || (required && array.Count == 0))
            throw new FormatException($"{path}: Add at least one.");

        if (array.Count > _maxItems)
            throw new FormatException($"{path}: Use at most {_maxItems}.");

        return [.. array.Select((item, i) => item as JsonObject ?? throw new FormatException($"{path}[{i}]: It must be an object."))];
    }

    private static string Name(JsonNode node, string path, HashSet<string> taken)
    {
        var name = ReadText(node)?.Trim();

        if (string.IsNullOrWhiteSpace(name))
            throw new FormatException($"{path}: It needs a name.");

        if (name.Length > 100)
            throw new FormatException($"{path}: Use at most 100 characters.");

        if (!taken.Add(name))
            throw new FormatException($"{path}: '{name}' is used twice.");

        return name;
    }

    /// <summary>
    /// A dotted path as JSONata, every name quoted, so that any name works and nothing else can be written.
    /// </summary>
    private static string Path(JsonNode node, string path, bool allowRoot = false)
    {
        var text = ReadText(node)?.Trim();

        if (string.IsNullOrEmpty(text) || text == "$")
            return allowRoot ? "$" : throw new FormatException($"{path}: It needs a path, for example steps.fetch.result.items.");

        if (text.Length > 500)
            throw new FormatException($"{path}: Use at most 500 characters.");

        var segments = text.Split('.');

        if (segments.Any(s => s.Length == 0 || s.Contains('`')))
            throw new FormatException($"{path}: Write names separated by dots, without backticks.");

        return string.Join('.', segments.Select(s => $"`{s}`"));
    }

    private static string LastSegment(string path) => path.Trim().Split('.')[^1];

    private static string Literal(JsonNode value) => value switch
    {
        null => "null",
        JsonValue v when v.GetValueKind() == JsonValueKind.String => JsonSerializer.Serialize(v.GetValue<string>()),
        JsonValue v when v.GetValueKind() is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null => v.ToJsonString(),
        _ => throw new FormatException("Config.conditions: A value must be text, a number, true, false or null."),
    };

    private static string StringValue(JsonNode value) => value is JsonValue v ? (v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : v.ToJsonString()) : "";

    private static string StringLiteral(JsonNode value) => JsonSerializer.Serialize(StringValue(value));

    private static string ReadText(JsonNode node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

    #endregion
}
