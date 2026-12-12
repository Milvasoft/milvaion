using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Workflows;

/// <summary>
/// The JSON Schema of a run's input. A subset of JSON Schema: keywords outside of it are rejected when the schema is saved,
/// so that nothing in a schema goes unchecked.
/// </summary>
public static class WorkflowInputSchema
{
    /// <summary>
    /// Largest input of a run, in bytes.
    /// </summary>
    public const int MaxInputBytes = 256 * 1024;

    private const int _maxSchemaLength = 64 * 1024;
    private const int _maxDepth = 32;
    private const int _maxErrors = 20;

    private static readonly TimeSpan _patternTimeout = TimeSpan.FromMilliseconds(200);
    private static readonly string[] _types = ["object", "array", "string", "number", "integer", "boolean", "null"];
    private static readonly string[] _annotations = ["title", "description", "default", "examples", "format", "$schema", "$comment", "readOnly", "writeOnly"];
    private static readonly string[] _counts = ["minLength", "maxLength", "minItems", "maxItems", "minProperties", "maxProperties"];
    private static readonly string[] _limits = ["minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum"];

    /// <summary>
    /// Checks a schema.
    /// </summary>
    /// <returns>One message per problem, naming the place in the schema.</returns>
    public static List<string> CheckSchema(JsonObject schema)
    {
        var errors = new List<string>();

        if (schema == null)
            return errors;

        if (schema.ToJsonString().Length > _maxSchemaLength)
            errors.Add($"InputSchema: It is longer than {_maxSchemaLength} characters.");
        else
            CheckSchema(schema, "InputSchema", 0, errors);

        return errors;
    }

    /// <summary>
    /// Checks the input of a run. The messages name fields, never values.
    /// </summary>
    /// <param name="schema">The workflow's input schema; null when it has none.</param>
    /// <param name="input">The input; null when the run has none, which counts as an empty object.</param>
    /// <param name="root">Name the messages give the input itself, for example <c>form</c> for the form of an approval.</param>
    public static List<string> Validate(JsonObject schema, JsonNode input, string root = "input")
    {
        var errors = new List<string>();

        try
        {
            var json = input?.ToJsonString() ?? string.Empty;

            if (Encoding.UTF8.GetByteCount(json) > MaxInputBytes)
                errors.Add($"{root}: It is larger than {MaxInputBytes / 1024} KB.");
            else if (json.Contains("\\u0000", StringComparison.Ordinal))
                errors.Add($"{root}: It contains a null character, which cannot be stored.");
            else if (schema != null)
                Validate(schema, input ?? new JsonObject(), root, errors);
        }
        catch (InvalidOperationException)
        {
            errors.Add($"{root}: It contains text that is not valid Unicode.");
        }

        return errors;
    }

    private static void CheckSchema(JsonNode node, string path, int depth, List<string> errors)
    {
        if (errors.Count >= _maxErrors)
            return;

        if (node is not JsonObject schema)
        {
            errors.Add($"{path}: It must be an object.");
            return;
        }

        if (depth > _maxDepth)
        {
            errors.Add($"{path}: It is nested too deeply.");
            return;
        }

        foreach (var (keyword, value) in schema)
        {
            var where = $"{path}.{keyword}";

            switch (keyword)
            {
                case "type":
                    if (!Types(value).Any() || Types(value).Any(t => !_types.Contains(t)))
                        errors.Add($"{where}: Use {string.Join(", ", _types)}.");

                    break;

                case "properties":
                    if (value is not JsonObject properties)
                        errors.Add($"{where}: It must be an object.");
                    else
                        foreach (var (name, property) in properties)
                            CheckSchema(property, $"{where}.{name}", depth + 1, errors);

                    break;

                case "items":
                    CheckSchema(value, where, depth + 1, errors);
                    break;

                case "additionalProperties":
                    if (value?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                        CheckSchema(value, where, depth + 1, errors);

                    break;

                case "required":
                    if (value is not JsonArray required || required.Any(r => Text(r) == null))
                        errors.Add($"{where}: It must be a list of names.");

                    break;

                case "enum":
                    if (value is not JsonArray { Count: > 0 })
                        errors.Add($"{where}: It must be a list of values.");

                    break;

                case "const":
                    break;

                case "pattern":
                    if (CreatePattern(Text(value)) == null)
                        errors.Add($"{where}: It must be a regular expression without look-around and back references.");

                    break;

                case "uniqueItems":
                    if (value?.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                        errors.Add($"{where}: It must be true or false.");

                    break;

                default:
                    if (_counts.Contains(keyword))
                    {
                        if (Number(value) is not decimal count || count < 0 || count != decimal.Truncate(count) || count > int.MaxValue)
                            errors.Add($"{where}: It must be a whole number that is not negative.");
                    }
                    else if (_limits.Contains(keyword))
                    {
                        if (Number(value) == null)
                            errors.Add($"{where}: It must be a number.");
                    }
                    else if (!_annotations.Contains(keyword))
                        errors.Add($"{where}: This keyword is not supported.");

                    break;
            }
        }
    }

    private static void Validate(JsonObject schema, JsonNode value, string path, List<string> errors)
    {
        if (errors.Count >= _maxErrors)
            return;

        if (schema["type"] is JsonNode type && !Types(type).Any(t => IsOfType(value, t)))
        {
            errors.Add($"{path}: It must be {string.Join(" or ", Types(type))}.");
            return;
        }

        if (schema["enum"] is JsonArray values && !values.Any(v => JsonNode.DeepEquals(v, value)))
            errors.Add($"{path}: It is not one of the allowed values.");

        if (schema.ContainsKey("const") && !JsonNode.DeepEquals(schema["const"], value))
            errors.Add($"{path}: It is not the allowed value.");

        switch (value)
        {
            case JsonObject obj:
                ValidateObject(schema, obj, path, errors);
                break;

            case JsonArray array:
                ValidateArray(schema, array, path, errors);
                break;

            case JsonValue when Text(value) is string text:
                // Characters, not UTF-16 units, as the specification says.
                var length = new StringInfo(text).LengthInTextElements;

                if (length < Number(schema["minLength"]))
                    errors.Add($"{path}: It is shorter than {schema["minLength"]} characters.");

                if (length > Number(schema["maxLength"]))
                    errors.Add($"{path}: It is longer than {schema["maxLength"]} characters.");

                if (Text(schema["pattern"]) is string pattern && !Matches(pattern, text))
                    errors.Add($"{path}: It does not match the pattern.");

                break;

            case JsonValue when Number(value) is decimal number:
                if (number < Number(schema["minimum"]) || number <= Number(schema["exclusiveMinimum"]))
                    errors.Add($"{path}: It is too small.");

                if (number > Number(schema["maximum"]) || number >= Number(schema["exclusiveMaximum"]))
                    errors.Add($"{path}: It is too large.");

                break;
        }
    }

    private static void ValidateObject(JsonObject schema, JsonObject value, string path, List<string> errors)
    {
        foreach (var name in (schema["required"] as JsonArray ?? []).Select(Text))
        {
            if (!value.ContainsKey(name))
                errors.Add($"{path}.{name}: It is required.");
        }

        if (value.Count < Number(schema["minProperties"]) || value.Count > Number(schema["maxProperties"]))
            errors.Add($"{path}: It has too few or too many properties.");

        var properties = schema["properties"] as JsonObject;
        var additional = schema["additionalProperties"];

        foreach (var (name, property) in value)
        {
            if (properties?[name] is JsonObject propertySchema)
                Validate(propertySchema, property, $"{path}.{name}", errors);
            else if (properties?.ContainsKey(name) == true)
                continue;
            else if (additional is JsonObject additionalSchema)
                Validate(additionalSchema, property, $"{path}.{name}", errors);
            else if (additional?.GetValueKind() == JsonValueKind.False && errors.Count < _maxErrors)
                errors.Add($"{path}: The property '{Shorten(name)}' is not allowed.");
        }
    }

    private static void ValidateArray(JsonObject schema, JsonArray value, string path, List<string> errors)
    {
        if (value.Count < Number(schema["minItems"]) || value.Count > Number(schema["maxItems"]))
            errors.Add($"{path}: It has too few or too many items.");

        if (schema["uniqueItems"]?.GetValueKind() == JsonValueKind.True && value.Select(v => v?.ToJsonString()).Distinct(StringComparer.Ordinal).Count() != value.Count)
            errors.Add($"{path}: Its items are not unique.");

        if (schema["items"] is not JsonObject items)
            return;

        for (var i = 0; i < value.Count; i++)
            Validate(items, value[i], $"{path}[{i}]", errors);
    }

    private static bool IsOfType(JsonNode value, string type) => type switch
    {
        "null" => value == null,
        "object" => value is JsonObject,
        "array" => value is JsonArray,
        "string" => Text(value) != null,
        "boolean" => value?.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        "number" => value?.GetValueKind() == JsonValueKind.Number,
        "integer" => Number(value) is decimal number && number == decimal.Truncate(number),
        _ => false,
    };

    private static IEnumerable<string> Types(JsonNode type) => type is JsonArray types ? types.Select(Text) : Text(type) is string single ? [single] : [];

    private static string Text(JsonNode node) => node is JsonValue && node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;

    private static decimal? Number(JsonNode node)
        => node is JsonValue && node.GetValueKind() == JsonValueKind.Number && decimal.TryParse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    // Non-backtracking, so that a pattern cannot be made to run for long.
    private static Regex CreatePattern(string pattern)
    {
        try
        {
            return pattern == null ? null : new Regex(pattern, RegexOptions.NonBacktracking | RegexOptions.CultureInvariant, _patternTimeout);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static bool Matches(string pattern, string text)
    {
        try
        {
            return CreatePattern(pattern)?.IsMatch(text) == true;
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static string Shorten(string text) => text.Length <= 50 ? text : $"{text[..50]}...";
}
