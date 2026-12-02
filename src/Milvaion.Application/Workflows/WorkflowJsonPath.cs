using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// Dot separated paths (<c>item.name</c>, <c>$.item.name</c>) used by condition clauses and data mappings.
/// </summary>
public static class WorkflowJsonPath
{
    /// <summary>
    /// Whether the path names at least one property and has no empty segment.
    /// </summary>
    public static bool IsValid(string path) => !string.IsNullOrWhiteSpace(path) && Segments(path).All(s => !string.IsNullOrWhiteSpace(s));

    /// <summary>
    /// Reads the value at <paramref name="path"/>. Property names match exactly first, then ignoring case.
    /// </summary>
    /// <returns>false when the path does not exist; a JSON null at the path is found, with a null value.</returns>
    public static bool TryGetValue(JsonNode json, string path, out JsonNode value)
    {
        value = json;

        foreach (var segment in Segments(path))
        {
            if (value is not JsonObject obj)
            {
                value = null;
                return false;
            }

            var key = obj.ContainsKey(segment) ? segment : obj.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, segment, StringComparison.OrdinalIgnoreCase));

            if (key == null)
            {
                value = null;
                return false;
            }

            value = obj[key];
        }

        return true;
    }

    /// <summary>
    /// Writes a value at <paramref name="path"/>, creating the objects on the way.
    /// </summary>
    public static void SetValue(JsonObject target, string path, JsonNode value)
    {
        var segments = Segments(path);
        var current = target;

        foreach (var segment in segments[..^1])
        {
            if (current[segment] is not JsonObject nested)
            {
                nested = [];
                current[segment] = nested;
            }

            current = nested;
        }

        current[segments[^1]] = value;
    }

    private static string[] Segments(string path) => path.TrimStart('$', '.').Split('.');
}
