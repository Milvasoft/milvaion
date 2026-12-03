using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Importing;

/// <summary>
/// Names, keys and hashes of imported items.
/// </summary>
public static partial class ImportNames
{
    /// <summary>
    /// Serializer of plans and specs: camel case, enums as text.
    /// </summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,

        // Files and plans are read by people; '<', '&' and quotes stay readable. Nothing here is put into HTML unencoded.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Lower case source name, as stored on imported items and used in tags.
    /// </summary>
    public static string SourceName(ImportSource source) => source switch
    {
        ImportSource.N8n => "n8n",
        ImportSource.Kubernetes => "kubernetes",
        _ => source.ToString().ToLowerInvariant()
    };

    /// <summary>
    /// The key of a plan item.
    /// </summary>
    public static string ItemKey(ImportItemKind kind, string originalId) => $"{kind.ToString().ToLowerInvariant()}:{originalId}";

    /// <summary>
    /// A step key (<c>^[a-z][a-z0-9_]{0,49}$</c>) made from a name, unique among <paramref name="taken"/>.
    /// </summary>
    public static string StepKey(string name, ISet<string> taken)
    {
        var key = NonKey().Replace((name ?? string.Empty).ToLowerInvariant(), "_").Trim('_');

        key = Underscores().Replace(key, "_");

        if (key.Length == 0 || !char.IsAsciiLetterLower(key[0]))
            key = "step_" + key;

        if (key.Length > 45)
            key = key[..45].TrimEnd('_');

        var candidate = key;

        for (var i = 2; taken.Contains(candidate); i++)
            candidate = $"{key}_{i}";

        taken.Add(candidate);

        return candidate;
    }

    /// <summary>
    /// A display name cut to the length jobs and workflows take.
    /// </summary>
    public static string DisplayName(string name, int max = 200)
    {
        name = string.IsNullOrWhiteSpace(name) ? "Imported" : name.Trim();

        return name.Length > max ? name[..max].TrimEnd() : name;
    }

    /// <summary>
    /// A C# identifier from a type or method name.
    /// </summary>
    public static string Identifier(string name)
    {
        var parts = NonIdentifier().Split(name ?? string.Empty).Where(p => p.Length > 0).Select(p => char.ToUpperInvariant(p[0]) + p[1..]);
        var id = string.Concat(parts);

        if (id.Length == 0 || !char.IsAsciiLetter(id[0]))
            id = "Imported" + id;

        return id;
    }

    /// <summary>
    /// SHA-256 of what an item creates, so that re-importing the same content is a no-op.
    /// </summary>
    public static string Hash(object spec)
    {
        var json = JsonSerializer.Serialize(spec, Json);

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
    }

    /// <summary>
    /// The version history of a job with its current state added, as an update of the job keeps it.
    /// </summary>
    public static List<string> AppendJobVersion(List<string> versions, ScheduledJob job) => Features.ScheduledJobs.UpdateScheduledJob.JobVersionHistory.Append(versions, job);

    /// <summary>
    /// A deep copy through JSON.
    /// </summary>
    public static JsonNode Clone(JsonNode node) => node?.DeepClone();

    [GeneratedRegex(@"[^a-z0-9_]+")]
    private static partial Regex NonKey();

    [GeneratedRegex(@"_{2,}")]
    private static partial Regex Underscores();

    [GeneratedRegex(@"[^A-Za-z0-9]+")]
    private static partial Regex NonIdentifier();
}
