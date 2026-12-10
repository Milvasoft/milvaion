using System.Text.Json;

namespace Milvaion.Application.Features.Account.Preferences;

/// <summary>
/// Reading, merging and checking the JSON object kept in <see cref="User.Preferences"/>.
/// </summary>
public static class AccountPreferences
{
    /// <summary>Most preferences one user can keep.</summary>
    public const int MaxKeys = 100;

    /// <summary>Longest preference name.</summary>
    public const int MaxKeyLength = 100;

    /// <summary>Largest stored object, in UTF-8 bytes.</summary>
    public const int MaxBytes = 32 * 1024;

    /// <summary>
    /// The stored preferences; an empty object for none, or for a value that is not a JSON object.
    /// </summary>
    public static Dictionary<string, JsonElement> Read(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];

        try
        {
            using var document = JsonDocument.Parse(json);

            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return [];

            return document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// The stored preferences with the changes applied: a change replaces the value of its key, and a null removes
    /// the key, so the panel sends only what changed and two tabs changing different keys do not overwrite each other.
    /// </summary>
    public static Dictionary<string, JsonElement> Merge(Dictionary<string, JsonElement> stored, IReadOnlyDictionary<string, JsonElement> changes)
    {
        var merged = new Dictionary<string, JsonElement>(stored, StringComparer.Ordinal);

        foreach (var (key, value) in changes ?? new Dictionary<string, JsonElement>())
        {
            if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                merged.Remove(key);
            else
                merged[key] = value.Clone();
        }

        return merged;
    }

    /// <summary>The preferences as stored; null when none is left.</summary>
    public static string Write(Dictionary<string, JsonElement> preferences) => preferences.Count == 0 ? null : JsonSerializer.Serialize(preferences);

    /// <summary>A name the panel can use: letters, digits, dot, dash and underscore.</summary>
    public static bool IsValidKey(string key) => !string.IsNullOrEmpty(key)
                                                 && key.Length <= MaxKeyLength
                                                 && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
}
