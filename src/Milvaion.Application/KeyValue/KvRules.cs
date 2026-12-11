using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Milvaion.Application.KeyValue;

/// <summary>
/// Names, values and limits of the key/value store. Free of I/O so the API, the workflow engine and the tests share them.
/// </summary>
public static partial class KvRules
{
    /// <summary>
    /// Namespace of a key given without one.
    /// </summary>
    public const string DefaultNamespace = "default";

    /// <summary>
    /// Largest value, in UTF-8 bytes. State between runs is small; files belong in a file store.
    /// </summary>
    public const int MaxValueBytes = 256 * 1024;

    /// <summary>
    /// Longest time to live: ten years.
    /// </summary>
    public const long MaxTtlSeconds = 10L * 366 * 24 * 3600;

    /// <summary>
    /// How often a write that lost a race reads the entry again before it gives up.
    /// </summary>
    public const int MaxWriteAttempts = 20;

    private static readonly JsonSerializerOptions _compact = new() { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Lower-case letters, digits, dot, dash and underscore; starts with a letter or digit.
    /// </summary>
    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]{0,99}$")]
    private static partial Regex NamespacePattern();

    /// <summary>
    /// Letters, digits and <c>. _ - : / @</c>; starts with a letter or digit.
    /// </summary>
    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._:/@-]{0,199}$")]
    private static partial Regex KeyPattern();

    /// <summary>
    /// The namespace as stored: trimmed, lower case, <see cref="DefaultNamespace"/> when empty.
    /// </summary>
    /// <exception cref="ArgumentException">The namespace is not valid.</exception>
    public static string NormalizeNamespace(string value)
    {
        var ns = string.IsNullOrWhiteSpace(value) ? DefaultNamespace : value.Trim().ToLowerInvariant();

        return NamespacePattern().IsMatch(ns)
            ? ns
            : throw new ArgumentException("A namespace is 1 to 100 lower-case letters, digits, '.', '-' or '_' and starts with a letter or digit.");
    }

    /// <summary>
    /// The key as stored: trimmed. Keys are case-sensitive.
    /// </summary>
    /// <exception cref="ArgumentException">The key is not valid.</exception>
    public static string NormalizeKey(string value)
    {
        var key = value?.Trim() ?? string.Empty;

        return KeyPattern().IsMatch(key)
            ? key
            : throw new ArgumentException("A key is 1 to 200 letters, digits, '.', '_', '-', ':', '/' or '@' and starts with a letter or digit.");
    }

    /// <summary>
    /// Whether the namespace and key are valid, without throwing.
    /// </summary>
    public static bool IsValid(string ns, string key) => (string.IsNullOrWhiteSpace(ns) || NamespacePattern().IsMatch(ns.Trim().ToLowerInvariant())) && KeyPattern().IsMatch(key?.Trim() ?? string.Empty);

    /// <summary>
    /// The value as compact JSON, with its type and size.
    /// </summary>
    /// <exception cref="ArgumentException">The value is larger than <see cref="MaxValueBytes"/>.</exception>
    public static (string Json, KvValueType Type, int Size) Serialize(JsonNode value)
    {
        var json = value == null ? "null" : value.ToJsonString(_compact);
        var size = Encoding.UTF8.GetByteCount(json);

        if (size > MaxValueBytes)
            throw new ArgumentException($"The value is larger than {MaxValueBytes / 1024} KB.");

        return (json, TypeOf(value), size);
    }

    /// <summary>
    /// Parses a value written as JSON text.
    /// </summary>
    /// <exception cref="ArgumentException">The text is not JSON.</exception>
    public static JsonNode Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = 64 });
        }
        catch (JsonException ex)
        {
            throw new ArgumentException($"The value is not valid JSON: {ex.Message}");
        }
    }

    /// <summary>
    /// JSON type of a value.
    /// </summary>
    public static KvValueType TypeOf(JsonNode value) => value?.GetValueKind() switch
    {
        null or JsonValueKind.Null or JsonValueKind.Undefined => KvValueType.Null,
        JsonValueKind.String => KvValueType.String,
        JsonValueKind.Number => KvValueType.Number,
        JsonValueKind.True or JsonValueKind.False => KvValueType.Boolean,
        JsonValueKind.Object => KvValueType.Object,
        _ => KvValueType.Array,
    };

    /// <summary>
    /// When an entry written at <paramref name="now"/> with <paramref name="ttlSeconds"/> expires; null for no expiry.
    /// </summary>
    /// <exception cref="ArgumentException">The time to live is not between 1 second and ten years.</exception>
    public static DateTime? ExpiresAt(long? ttlSeconds, DateTime now)
    {
        if (ttlSeconds is null or 0)
            return null;

        if (ttlSeconds < 0 || ttlSeconds > MaxTtlSeconds)
            throw new ArgumentException("The time to live must be between 1 second and ten years; 0 or empty for no expiry.");

        return now.AddSeconds(ttlSeconds.Value);
    }

    /// <summary>
    /// Whether an entry is there to read: it exists and has not expired.
    /// </summary>
    public static bool IsLive(KvEntry entry, DateTime now) => entry != null && (entry.ExpiresAt == null || entry.ExpiresAt > now);

    /// <summary>
    /// The value of a counter after adding <paramref name="by"/>. A missing or expired entry counts from 0.
    /// </summary>
    /// <exception cref="ArgumentException">The current value is not a number, or the sum does not fit.</exception>
    public static decimal Increment(string currentJson, decimal by) => Calculate(currentJson, KvArithmetic.Add, by);

    /// <summary>
    /// The value of a number after an arithmetic operation with <paramref name="operand"/>. A missing or expired entry
    /// counts as 0.
    /// </summary>
    /// <exception cref="ArgumentException">The current value is not a number, the operand is 0 for a division, or the
    /// result does not fit.</exception>
    public static decimal Calculate(string currentJson, KvArithmetic operation, decimal operand)
    {
        var current = 0m;

        if (currentJson != null && currentJson != "null")
        {
            var node = Parse(currentJson);

            if (node?.GetValueKind() != JsonValueKind.Number || !decimal.TryParse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out current))
                throw new ArgumentException(operation == KvArithmetic.Add ? "Only a number can be incremented." : "Only a number can be calculated with.");
        }

        if (operation == KvArithmetic.Divide && operand == 0)
            throw new ArgumentException("A number cannot be divided by 0.");

        try
        {
            return operation switch
            {
                KvArithmetic.Subtract => current - operand,
                KvArithmetic.Multiply => current * operand,
                KvArithmetic.Divide => current / operand,
                _ => current + operand,
            };
        }
        catch (OverflowException)
        {
            throw new ArgumentException("The counter is too large.");
        }
    }

    /// <summary>
    /// A number as compact JSON: no trailing zeros, no exponent.
    /// </summary>
    public static string NumberJson(decimal value) => (value / 1.0000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// The first characters of a value, for lists.
    /// </summary>
    public static string Preview(string json, int length = 200) => json == null ? null : json.Length <= length ? json : json[..length] + "…";
}
