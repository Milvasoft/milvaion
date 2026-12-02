using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Milvaion.Ai;

/// <summary>
/// Provider-independent helpers: prompt templating, JSON answer parsing and error classification.
/// </summary>
public static partial class AiPromptHelper
{
    /// <summary>
    /// Instruction appended to the system prompt when the job asks for JSON.
    /// </summary>
    public const string JsonInstruction = "Respond with a single valid JSON object only. Do not wrap it in markdown code fences and do not add any text before or after it.";

    /// <summary>
    /// Replaces {{name}} placeholders with values from <paramref name="variables"/> (case-insensitive). Strings are inserted
    /// as is, other values as JSON. Placeholders without a value are left untouched so a typo stays visible.
    /// </summary>
    public static string Render(string template, IReadOnlyDictionary<string, object> variables)
    {
        if (string.IsNullOrEmpty(template) || variables == null || variables.Count == 0)
            return template;

        var lookup = new Dictionary<string, object>(variables, StringComparer.OrdinalIgnoreCase);

        return PlaceholderRegex().Replace(template, match =>
        {
            var name = match.Groups[1].Value;

            return lookup.TryGetValue(name, out var value) ? FormatValue(value) : match.Value;
        });
    }

    /// <summary>
    /// Parses a JSON answer, tolerating a markdown code fence or text around the object.
    /// </summary>
    /// <returns>The parsed node, or null when the text holds no valid JSON object or array.</returns>
    public static JsonNode ParseJsonAnswer(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var candidate = text.Trim();

        var fence = CodeFenceRegex().Match(candidate);

        if (fence.Success)
            candidate = fence.Groups[1].Value.Trim();

        if (TryParse(candidate, out var node))
            return node;

        // Text around the JSON: take the outermost object or array.
        var start = candidate.IndexOfAny(['{', '[']);

        if (start < 0)
            return null;

        var close = candidate[start] == '{' ? '}' : ']';
        var end = candidate.LastIndexOf(close);

        return end > start && TryParse(candidate[start..(end + 1)], out node) ? node : null;
    }

    /// <summary>
    /// Whether an HTTP status from a provider is worth retrying: timeouts, conflicts, rate limits and server errors.
    /// </summary>
    public static bool IsTransientStatus(int statusCode) => statusCode is 408 or 409 or 429 || statusCode >= 500;

    /// <summary>
    /// Tool arguments, with nothing written as an empty object.
    /// </summary>
    internal static string EmptyObjectIfBlank(string json) => string.IsNullOrWhiteSpace(json) ? "{}" : json;

    private static bool TryParse(string json, out JsonNode node)
    {
        try
        {
            node = JsonNode.Parse(json);

            return node is JsonObject or JsonArray;
        }
        catch (JsonException)
        {
            node = null;

            return false;
        }
    }

    private static string FormatValue(object value) => value switch
    {
        null => string.Empty,
        string s => s,
        JsonElement { ValueKind: JsonValueKind.String } e => e.GetString(),
        JsonElement e => e.GetRawText(),
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonNode n => n.ToJsonString(),
        _ => JsonSerializer.Serialize(value)
    };

    [GeneratedRegex(@"\{\{\s*([A-Za-z0-9_.\-]+)\s*\}\}")]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"^```(?:json|JSON)?\s*\n?(.*?)\n?```\s*$", RegexOptions.Singleline)]
    private static partial Regex CodeFenceRegex();
}
