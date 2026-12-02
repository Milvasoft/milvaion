using System.Text.Json;

namespace Milvaion.Application.Connectors;

/// <summary>
/// The connectors that come with Milvaion.
/// </summary>
public static class BuiltInConnectors
{
    private static readonly Lazy<IReadOnlyList<ConnectorDefinition>> _all = new(Load);

    /// <summary>Every built-in connector.</summary>
    public static IReadOnlyList<ConnectorDefinition> All => _all.Value;

    /// <summary>The connector with that key and version, the newest without a version, or null.</summary>
    public static ConnectorDefinition Find(string key, int? version = null)
        => All.Where(c => c.Key == key && (version == null || c.Version == version)).MaxBy(c => c.Version);

    private static List<ConnectorDefinition> Load()
    {
        var assembly = typeof(BuiltInConnectors).Assembly;

        return [.. assembly.GetManifestResourceNames().Where(n => n.Contains(".Connectors.BuiltIn.", StringComparison.Ordinal)).Select(Read).OrderBy(c => c.Name, StringComparer.Ordinal)];

        ConnectorDefinition Read(string resource)
        {
            using var stream = assembly.GetManifestResourceStream(resource);

            return JsonSerializer.Deserialize<ConnectorDefinition>(stream, ConnectorDefinition.JsonOptions);
        }
    }
}
