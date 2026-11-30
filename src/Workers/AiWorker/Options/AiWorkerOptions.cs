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

/// <summary>
/// One AI provider account.
/// </summary>
public class AiProviderConfig
{
    /// <summary>
    /// Which API this configuration talks to.
    /// </summary>
    public AiProviderType Type { get; set; }

    /// <summary>
    /// API key. Prefer an environment variable (AiConfig__Providers__Claude__ApiKey) over writing it into appsettings.json.
    /// </summary>
    public string ApiKey { get; set; }

    /// <summary>
    /// Optional endpoint override. For <see cref="AiProviderType.OpenAI"/> this points the worker at any OpenAI-compatible API
    /// (Azure OpenAI, OpenRouter, Groq, DeepSeek, a local Ollama at http://ollama:11434/v1, ...).
    /// </summary>
    public string BaseUrl { get; set; }

    /// <summary>
    /// Model used when job data does not name one.
    /// </summary>
    public string DefaultModel { get; set; }

    /// <summary>
    /// Models offered as choices in the dashboard's job form. A job that picks one of them without naming a configuration
    /// runs on this configuration. Jobs may still name any other model the provider accepts.
    /// </summary>
    public List<string> Models { get; set; } = [];

    /// <summary>
    /// DefaultModel followed by Models, without blanks or duplicates.
    /// </summary>
    public IEnumerable<string> GetModels() => new[] { DefaultModel }.Concat(Models ?? [])
                                                                     .Where(m => !string.IsNullOrWhiteSpace(m))
                                                                     .Select(m => m.Trim())
                                                                     .Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Request timeout in seconds.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 300;
}

/// <summary>
/// Supported provider APIs.
/// </summary>
public enum AiProviderType
{
    /// <summary>Anthropic Claude (Messages API).</summary>
    Anthropic,

    /// <summary>OpenAI Chat Completions, and any OpenAI-compatible endpoint through <see cref="AiProviderConfig.BaseUrl"/>.</summary>
    OpenAI,

    /// <summary>Google Gemini (Generative Language API).</summary>
    Gemini
}
