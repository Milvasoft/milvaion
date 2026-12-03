using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Connectors;

/// <summary>
/// Checks a value against the part of JSON Schema that describes action inputs. Keywords it does not know are ignored;
/// <c>pattern</c> is one of them, since a pattern from an imported document could take forever to match.
/// </summary>
public static class ConnectorSchema
{
    private const int _maxDepth = 64;

    /// <summary>
    /// The first problem of <paramref name="value"/>, or null.
    /// </summary>
    public static string Validate(JsonNode value, JsonNode schema) => Validate(value, schema, "input", 0);

    private static string Validate(JsonNode value, JsonNode schemaNode, string path, int depth)
    {
        if (depth > _maxDepth)
            return $"{path} is nested too deeply.";

        if (schemaNode is not JsonObject schema)
            return null;

        if (value is null && schema["nullable"] is JsonValue nullable && nullable.TryGetValue<bool>(out var isNullable) && isNullable)
            return null;

        if (schema["type"] is { } type && !MatchesType(value, type))
            return $"{path} must be {Describe(type)}.";

        if (schema["enum"] is JsonArray allowed && !allowed.Any(a => JsonNode.DeepEquals(a, value)))
            return $"{path} must be one of {allowed.ToJsonString()}.";

        return value switch
        {
            JsonObject obj => ValidateObject(obj, schema, path, depth),
            JsonArray array => ValidateArray(array, schema, path, depth),
            JsonValue scalar => ValidateScalar(scalar, schema, path),
            _ => null
        };
    }

    private static string ValidateObject(JsonObject obj, JsonObject schema, string path, int depth)
    {
        foreach (var node in schema["required"] as JsonArray ?? [])
        {
            if (node is JsonValue required && required.TryGetValue<string>(out var name) && (!obj.TryGetPropertyValue(name, out var found) || found is null))
                return $"{path}.{name} is required.";
        }

        var properties = schema["properties"] as JsonObject;

        // The input itself takes known names only; what is nested follows its schema.
        var isClosed = depth == 0 || (schema["additionalProperties"] is JsonValue additional && additional.TryGetValue<bool>(out var isAllowed) && !isAllowed);

        foreach (var (name, item) in obj)
        {
            if (properties != null && properties.TryGetPropertyValue(name, out var propertySchema))
            {
                // An optional field may be left null.
                if (item is not null && Validate(item, propertySchema, $"{path}.{name}", depth + 1) is { } problem)
                    return problem;
            }
            else if (isClosed)
                return $"{path}.{name} is not known.";
        }

        return null;
    }

    private static string ValidateArray(JsonArray array, JsonObject schema, string path, int depth)
    {
        if (AsNumber(schema["maxItems"]) is { } maxItems && array.Count > maxItems)
            return $"{path} must have at most {maxItems} items.";

        if (AsNumber(schema["minItems"]) is { } minItems && array.Count < minItems)
            return $"{path} must have at least {minItems} items.";

        return array.Select((item, i) => Validate(item, schema["items"], $"{path}[{i}]", depth + 1)).FirstOrDefault(p => p != null);
    }

    private static string ValidateScalar(JsonValue value, JsonObject schema, string path)
    {
        if (value.GetValueKind() == JsonValueKind.String)
        {
            var length = value.GetValue<string>().Length;

            if (AsNumber(schema["minLength"]) is { } minLength && length < minLength)
                return $"{path} must be at least {minLength} characters.";

            if (AsNumber(schema["maxLength"]) is { } maxLength && length > maxLength)
                return $"{path} must be at most {maxLength} characters.";
        }
        else if (AsNumber(value) is { } number)
        {
            if (AsNumber(schema["minimum"]) is { } minimum && number < minimum)
                return $"{path} must be at least {minimum}.";

            if (AsNumber(schema["maximum"]) is { } maximum && number > maximum)
                return $"{path} must be at most {maximum}.";
        }

        return null;
    }

    private static double? AsNumber(JsonNode node)
        => Kind(node) == JsonValueKind.Number && double.TryParse(node.ToJsonString(), CultureInfo.InvariantCulture, out var number) ? number : null;

    private static bool MatchesType(JsonNode value, JsonNode type)
    {
        if (type is JsonArray types)
            return types.Any(t => MatchesType(value, t));

        if (type is not JsonValue name || !name.TryGetValue<string>(out var text))
            return true;

        return text switch
        {
            "object" => value is JsonObject,
            "array" => value is JsonArray,
            "null" => value is null,
            "string" => Kind(value) == JsonValueKind.String,
            "boolean" => Kind(value) is JsonValueKind.True or JsonValueKind.False,
            "number" => Kind(value) == JsonValueKind.Number,
            "integer" => AsNumber(value) is { } number && Math.Floor(number) == number,
            _ => true
        };
    }

    private static JsonValueKind Kind(JsonNode value) => value?.GetValueKind() ?? JsonValueKind.Null;

    private static string Describe(JsonNode type) => type is JsonArray types ? $"one of {types.ToJsonString()}" : $"of type {type}";
}
