using System.Text;
using System.Text.Json.Nodes;

namespace Fulow.Application.Features.Workflows;

/// <summary>
/// Keeps the order of the fields of an input schema. PostgreSQL stores jsonb objects with their keys sorted (shorter
/// keys first, then by bytes), so the order the author gave the properties is lost on save. It is written to
/// <see cref="Key"/> instead, and forms list the fields in that order.
/// </summary>
public static class InputSchemaOrder
{
    /// <summary>The keyword that holds the names of the properties in the author's order.</summary>
    public const string Key = "x-order";

    /// <summary>
    /// The schema with <see cref="Key"/> set to the order of its properties. A schema read back from the database
    /// (its properties in jsonb order) keeps the order it already has; any other order is the author's and replaces it.
    /// </summary>
    public static JsonObject Keep(JsonObject schema)
    {
        if (schema?["properties"] is not JsonObject properties)
            return schema;

        var names = properties.Select(p => p.Key).ToList();

        if (names.Count < 2)
        {
            schema.Remove(Key);

            return schema;
        }

        var stored = (schema[Key] as JsonArray)?.Select(n => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
                                                .Where(s => s != null && properties.ContainsKey(s))
                                                .Distinct(StringComparer.Ordinal)
                                                .ToList();

        var order = stored is { Count: > 0 } && InDatabaseOrder(names)
            ? [.. stored, .. names.Where(n => !stored.Contains(n, StringComparer.Ordinal))]
            : names;

        schema[Key] = new JsonArray([.. order.Select(n => (JsonNode)JsonValue.Create(n))]);

        return schema;
    }

    /// <summary>Whether the names are in the order PostgreSQL keeps the keys of a jsonb object.</summary>
    public static bool InDatabaseOrder(IReadOnlyList<string> names)
    {
        for (var i = 1; i < names.Count; i++)
            if (CompareAsJsonb(names[i - 1], names[i]) > 0)
                return false;

        return true;
    }

    private static int CompareAsJsonb(string a, string b)
    {
        var x = Encoding.UTF8.GetBytes(a);
        var y = Encoding.UTF8.GetBytes(b);

        return x.Length != y.Length ? x.Length.CompareTo(y.Length) : x.AsSpan().SequenceCompareTo(y);
    }
}
