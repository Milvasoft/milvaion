using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Fulow.Application.Importing.Sources;

/// <summary>
/// Converts the n8n nodes that only reshape data: Edit Fields (Set) becomes a JSONata expression of a Transform node, and
/// a Code node becomes a script of the Script worker with n8n's helpers (<c>$input</c>, <c>$json</c>, <c>items</c>) put
/// in front of it. The import only writes the code down, it never runs it.
/// </summary>
internal static partial class N8nDataNodes
{
    /// <summary>File the script reads its input from.</summary>
    public const string InputFile = "n8n-input.json";

    /// <summary>Output key that holds what the code returned.</summary>
    public const string OutputKey = "data";

    #region Edit Fields

    /// <summary>
    /// The JSONata expression that gives the fields of an Edit Fields node.
    /// </summary>
    public static string SetExpression(JsonObject p, double typeVersion, N8nScope scope, List<string> problems)
    {
        var keepOthers = typeVersion >= 3.3 ? p.Bool("includeOtherFields") : typeVersion >= 3 ? p.Text("include") is not "none" : !p.Bool("keepOnlySet");
        string fields;

        if (p.Text("mode") == "raw")
        {
            if (p.Text("jsonOutput") is not { Length: > 0 } raw)
                throw new FormatException("the JSON output is empty.");

            // With '=' the text is a template that gives JSON once its expressions are filled in, which JSONata cannot parse.
            if (raw.StartsWith('=') && raw.Contains("{{", StringComparison.Ordinal))
                throw new FormatException("its JSON output is put together from expressions. Write the fields in a Transform step.");

            fields = Parse(raw.TrimStart('=')).ToJsonString();
        }
        else
        {
            var tree = new JsonObject();

            foreach (var (name, value, type) in Fields(p))
            {
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                if (name.StartsWith('='))
                {
                    problems.Add($"The name of the field '{name}' is an expression; it was left out.");
                    continue;
                }

                Put(tree, p["options"] is JsonObject options && options["dotNotation"]?.ToString() == "false" ? [name] : name.Split('.'), Value(value, type, scope, problems));
            }

            fields = Render(tree);
        }

        if (!keepOthers)
            return fields;

        if (scope.Json == null)
        {
            problems.Add("The node kept the other fields of its input, but it has no input in Fulow.");
            return fields;
        }

        return $"$merge([{JsonataPath(scope.Json)}, {fields}])";
    }

    private static IEnumerable<(string Name, JsonNode Value, string Type)> Fields(JsonObject p)
    {
        // 3.3 and later.
        if (p["assignments"]?["assignments"] is JsonArray assignments)
            return assignments.OfType<JsonObject>().Select(a => (a.Text("name"), a["value"], a.Text("type") ?? "string"));

        // 3.0 to 3.2: { name, type: "numberValue", numberValue }.
        if (p["fields"]?["values"] is JsonArray values)
            return values.OfType<JsonObject>().Select(v => (v.Text("name"), v[v.Text("type") ?? "stringValue"], (v.Text("type") ?? "stringValue").Replace("Value", string.Empty, StringComparison.Ordinal)));

        // 1 and 2: a list per type.
        if (p["values"] is JsonObject byType)
            return byType.SelectMany(t => (t.Value as JsonArray ?? []).OfType<JsonObject>().Select(v => (v.Text("name"), v["value"], t.Key)));

        return [];
    }

    private static string Value(JsonNode value, string type, N8nScope scope, List<string> problems)
    {
        if (value is JsonValue && value.GetValueKind() == JsonValueKind.String)
        {
            var text = value.GetValue<string>();

            if (text.StartsWith('='))
                return Template(text[1..], scope, problems);

            return type switch
            {
                "number" when double.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var number) => number.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                "boolean" when bool.TryParse(text, out var flag) => flag ? "true" : "false",
                "array" or "object" => Parse(text).ToJsonString(),
                _ => JsonSerializer.Serialize(text)
            };
        }

        return value?.ToJsonString() ?? "null";
    }

    /// <summary>A template as JSONata: one reference keeps its type, text around references is joined.</summary>
    private static string Template(string template, N8nScope scope, List<string> problems)
    {
        var blocks = Block().Matches(template);

        if (blocks.Count == 0)
            return JsonSerializer.Serialize(template);

        var parts = new List<string>();
        var last = 0;

        foreach (Match block in blocks)
        {
            if (block.Index > last)
                parts.Add(JsonSerializer.Serialize(template[last..block.Index]));

            var found = new List<string>();
            var code = N8nExpressions.TranslateCode(block.Groups["code"].Value, scope, found);

            if (found.Count == 0 && Operand(code) is { } operand)
                parts.Add(operand);
            else
            {
                problems.AddRange(found.Count > 0 ? found : [$"'{block.Groups["code"].Value.Trim()}' is more than a reference. Write it in JSONata in the Transform step."]);
                parts.Add(JsonSerializer.Serialize($"TODO {block.Groups["code"].Value.Trim()}"));
            }

            last = block.Index + block.Length;
        }

        if (last < template.Length)
            parts.Add(JsonSerializer.Serialize(template[last..]));

        return string.Join(" & ", parts);
    }

    private static string Operand(string code)
    {
        if (Reference().IsMatch(code))
            return JsonataPath(code);

        if (code is "true" or "false" or "null" || Number().IsMatch(code))
            return code;

        return code == "now()" ? "$now()" : null;
    }

    /// <summary>A Fulow reference as a JSONata path: <c>a["b c"][0]</c> becomes <c>a.`b c`[0]</c>.</summary>
    internal static string JsonataPath(string path)
        => QuotedPart().Replace(path, m => $".`{m.Groups["name"].Value}`");

    private static void Put(JsonObject tree, string[] path, string expression)
    {
        for (var i = 0; i < path.Length - 1; i++)
        {
            if (tree[path[i]] is not JsonObject child)
                tree[path[i]] = child = [];

            tree = child;
        }

        tree[path[^1]] = expression;
    }

    private static string Render(JsonObject tree)
        => "{" + string.Join(", ", tree.Select(f => $"{JsonSerializer.Serialize(f.Key)}: {(f.Value is JsonObject child ? Render(child) : f.Value.GetValue<string>())}")) + "}";

    private static JsonNode Parse(string json)
    {
        try
        {
            return JsonNode.Parse(json) ?? throw new FormatException("a field holds no JSON value.");
        }
        catch (JsonException)
        {
            throw new FormatException("a field holds text that is not JSON.");
        }
    }

    #endregion

    #region Code

    /// <summary>
    /// Job data of the Script worker that runs the code of a Code node.
    /// </summary>
    public static JsonObject Script(JsonObject p, N8nScope scope, List<string> problems)
    {
        var python = p.Text("language") is "python" or "pythonNative";
        var code = (python ? p.Text("pythonCode") : p.Text("jsCode") ?? p.Text("functionCode")) ?? string.Empty;
        var eachItem = p.Text("mode") == "runOnceForEachItem" || (p.Text("functionCode") != null && p.Text("jsCode") == null && code.Contains("item.", StringComparison.Ordinal) && !code.Contains("items", StringComparison.Ordinal));

        if (string.IsNullOrWhiteSpace(code))
            throw new FormatException("the code is empty.");

        // Fulow would read the braces as an expression of its own.
        if (code.Contains("{{", StringComparison.Ordinal))
            throw new FormatException("the code holds '{{', which Fulow reads as an expression. Put a space between the braces in n8n and import it again.");

        var unsupported = Unsupported().Matches(code).Select(m => m.Value.TrimEnd('(', '.')).Distinct().ToList();

        if (unsupported.Count > 0)
            problems.Add($"The code uses {string.Join(", ", unsupported)}, which n8n provides and the Script worker does not. Change those lines.");

        // Only the nodes the code names are sent along.
        var nodes = scope.Nodes.Where(n => code.Contains(n.Key, StringComparison.Ordinal)).ToList();
        var input = new StringBuilder("{\"input\": ").Append(Input(scope.Json, scope.JsonIsWebhook)).Append(", \"nodes\": {");

        input.Append(string.Join(", ", nodes.Select(n => $"{JsonSerializer.Serialize(n.Key)}: {Input(n.Value.Root, n.Value.IsWebhook)}"))).Append("} }");

        return new JsonObject
        {
            ["language"] = python ? "Python" : "Node",
            ["code"] = python ? PythonScript(code, eachItem) : NodeScript(code, eachItem),
            ["inputFiles"] = new JsonObject { [InputFile] = input.ToString() },
        };

        static string Input(string root, bool webhook)
            => root == null ? "[]" : webhook ? $"{{\"body\": {{{{ toJson({root}) }}}} }}" : $"{{{{ toJson({root}) }}}}";
    }

    private static string NodeScript(string code, bool eachItem) => $$"""
        // Added by the import: what n8n gives a Code node.
        const __data = JSON.parse(require('fs').readFileSync('{{InputFile}}', 'utf8'));
        const __items = v => v == null ? [] : (Array.isArray(v) ? v : [v]).map(json => ({ json }));
        const __access = list => ({ all: () => list, first: () => list[0], last: () => list[list.length - 1], item: list[0] });
        const __output = value => {
          const list = (Array.isArray(value) ? value : value == null ? [] : [value]).map(i => i && typeof i === 'object' && 'json' in i ? i.json : i);
          require('fs').writeFileSync(process.env.FULOW_OUTPUTS_FILE, JSON.stringify({ {{OutputKey}}: list.length === 1 ? list[0] : list }));
        };
        const $ = name => __access(__items(__data.nodes[name]));
        const __all = __items(__data.input);

        {{(eachItem
            ? "const __run = async (item, $json, $input, $itemIndex) => {"
            : "const __run = async (items, $json, $input) => {")}}
        // The code of the n8n node.
        {{code}}
        };

        (async () => {
        {{(eachItem
            ? "  const results = [];\n  for (let i = 0; i < __all.length; i++) results.push(...[await __run(__all[i], __all[i].json, { ...__access(__all), item: __all[i] }, i)].flat());\n  __output(results);"
            : "  __output(await __run(__all, __all[0]?.json, __access(__all)));")}}
        })().catch(error => { console.error(error); process.exit(1); });
        """.ReplaceLineEndings("\n");

    private static string PythonScript(string code, bool eachItem) => $$"""
        # Added by the import: what n8n gives a Code node.
        import json as __json, os as __os
        with open('{{InputFile}}', encoding='utf-8') as __file:
            __data = __json.load(__file)
        def __to_items(value):
            return [] if value is None else [{'json': v} for v in (value if isinstance(value, list) else [value])]
        class __Access:
            def __init__(self, items, item=None):
                self._items, self.item = items, item or (items[0] if items else None)
            def all(self): return self._items
            def first(self): return self._items[0]
            def last(self): return self._items[-1]
        def _(name): return __Access(__to_items(__data['nodes'].get(name)))
        __all = __to_items(__data['input'])

        def __run(_items, _item, _json, _input):
            # The code of the n8n node.
        {{Indent(code)}}

        {{(eachItem
            ? "__result = [__run(__all, i, i['json'], __Access(__all, i)) for i in __all]"
            : "__result = __run(__all, __all[0] if __all else None, __all[0]['json'] if __all else None, __Access(__all))")}}
        __list = [i['json'] if isinstance(i, dict) and 'json' in i else i for i in (__result if isinstance(__result, list) else [] if __result is None else [__result])]
        with open(__os.environ['FULOW_OUTPUTS_FILE'], 'w', encoding='utf-8') as __file:
            __json.dump({'{{OutputKey}}': __list[0] if len(__list) == 1 else __list}, __file)
        """.ReplaceLineEndings("\n");

    private static string Indent(string code) => string.Join("\n", code.ReplaceLineEndings("\n").Split('\n').Select(line => line.Length == 0 ? line : "    " + line));

    #endregion

    [GeneratedRegex(@"\{\{(?<code>(?:(?!\}\}).)*)\}\}", RegexOptions.Singleline)]
    private static partial Regex Block();

    [GeneratedRegex(@"^(?:steps|input|run)(?:\.[A-Za-z_][A-Za-z0-9_]*|\[\d+\]|\[(?:""[^""`]*""|'[^'`]*')\])*$")]
    private static partial Regex Reference();

    [GeneratedRegex(@"\[(?:""(?<name>[^""`]*)""|'(?<name>[^'`]*)')\]")]
    private static partial Regex QuotedPart();

    [GeneratedRegex(@"^-?\d+(?:\.\d+)?$")]
    private static partial Regex Number();

    // Helpers of n8n's own runtime.
    [GeneratedRegex(@"\$(?:helpers|env|vars|secrets|workflow|execution|prevNode|runIndex|jmespath|getWorkflowStaticData|now|today|fromAI|evaluateExpression)\b|\bthis\.helpers\b|\bDateTime\.|\bgetWorkflowStaticData\(|\.binary\b|\.itemMatching\(|\.pairedItem\(")]
    private static partial Regex Unsupported();
}
