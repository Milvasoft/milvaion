using System.Text.Json.Serialization;

namespace Fulow.Ai;

/// <summary>
/// One AI provider account: which API, where it is, the key and the models.
/// </summary>
public class AiProviderConfig
{
    /// <summary>
    /// Which API this configuration talks to.
    /// </summary>
    public AiProviderType Type { get; set; }

    /// <summary>
    /// API key. In appsettings prefer an environment variable (AiConfig__Providers__Claude__ApiKey) over writing it into the file.
    /// </summary>
    public string ApiKey { get; set; }

    /// <summary>
    /// Optional endpoint override. For <see cref="AiProviderType.OpenAI"/> this points the client at any OpenAI-compatible API
    /// (Azure OpenAI, OpenRouter, Groq, DeepSeek, a local Ollama at http://ollama:11434/v1, ...).
    /// </summary>
    public string BaseUrl { get; set; }

    /// <summary>
    /// Model used when the request does not name one.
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

    /// <summary>
    /// How the model calls tools. With <see cref="AiToolCalling.Json"/> the client describes the tools in the prompt and reads
    /// the calls from the model's JSON answer.
    /// </summary>
    public AiToolCalling ToolCalling { get; set; } = AiToolCalling.Native;

    /// <summary>
    /// Whether a host that allows it per connection may contact a private address for this one. Never sent to a worker.
    /// </summary>
    [JsonIgnore]
    public bool AllowPrivateNetwork { get; set; }

    /// <summary>
    /// Whether the API can be called without a key: a local OpenAI-compatible server usually needs none.
    /// </summary>
    [JsonIgnore]
    public bool AllowsMissingKey => Type is AiProviderType.OpenAI or AiProviderType.OpenAICompatible && !string.IsNullOrWhiteSpace(BaseUrl);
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
    Gemini,

    /// <summary>An OpenAI-compatible API other than OpenAI itself. Needs <see cref="AiProviderConfig.BaseUrl"/>.</summary>
    OpenAICompatible
}
