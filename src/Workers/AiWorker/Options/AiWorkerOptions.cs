using Milvaion.Ai;

namespace AiWorker.Options;

/// <summary>
/// Configuration options for the AI Worker.
/// </summary>
public class AiWorkerOptions
{
    /// <summary>
    /// Configuration section key in appsettings.json.
    /// </summary>
    public const string SectionKey = "AiConfig";

    /// <summary>
    /// Named provider configurations available to jobs. Key is the alias jobs select (e.g. "Claude", "OpenAI", "Gemini").
    /// </summary>
    public Dictionary<string, AiProviderConfig> Providers { get; set; } = [];

    /// <summary>
    /// Provider configuration used when job data does not name one.
    /// </summary>
    public string DefaultConfigName { get; set; }

    /// <summary>
    /// Every model offered in the dashboard: each configuration's DefaultModel and Models, without duplicates, in
    /// configuration order.
    /// </summary>
    public IReadOnlyList<string> GetModelChoices() => [.. Providers.Values.SelectMany(p => p.GetModels()).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Finds a provider configuration by alias (case-insensitive). Without an alias it takes the configuration whose model
    /// list holds <paramref name="model"/> (the default configuration first), then <see cref="DefaultConfigName"/>, then the
    /// only configuration when there is exactly one.
    /// </summary>
    public AiProviderConfig Resolve(string configName, out string resolvedName, string model = null)
    {
        var name = configName;

        if (string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(model))
            name = Providers.OrderByDescending(p => string.Equals(p.Key, DefaultConfigName, StringComparison.OrdinalIgnoreCase))
                            .FirstOrDefault(p => p.Value.GetModels().Contains(model.Trim(), StringComparer.OrdinalIgnoreCase)).Key;

        if (string.IsNullOrWhiteSpace(name))
            name = DefaultConfigName;

        if (string.IsNullOrWhiteSpace(name) && Providers.Count == 1)
            name = Providers.Keys.First();

        resolvedName = Providers.Keys.FirstOrDefault(k => string.Equals(k, name, StringComparison.OrdinalIgnoreCase));

        return resolvedName == null ? null : Providers[resolvedName];
    }
}
