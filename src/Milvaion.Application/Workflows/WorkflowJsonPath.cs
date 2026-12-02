using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// Dot separated paths (<c>item.name</c>, <c>$.item.name</c>) used by version 1 condition clauses and data mappings.
/// </summary>
public static class WorkflowJsonPath
{
    /// <summary>
    /// Whether the path names at least one property and has no empty segment.
    /// </summary>
    public static bool IsValid(string path) => !string.IsNullOrWhiteSpace(path) && Segments(path).All(s => !string.IsNullOrWhiteSpace(s));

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
