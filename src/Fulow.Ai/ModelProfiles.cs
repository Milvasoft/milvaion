using System.Text.RegularExpressions;

namespace Fulow.Ai;

/// <summary>How a model calls tools.</summary>
public enum AiToolCalling : byte
{
    /// <summary>Through the provider's own tool calls.</summary>
    Native = 0,

    /// <summary>
    /// The model answers with JSON that names the tool and its arguments; Fulow turns it into a tool call. For local servers
    /// whose models do not call tools themselves.
    /// </summary>
    Json = 1,
}

/// <summary>How large a model is, for the assistant: a small one gets fewer tools at once and a written-out request.</summary>
public enum AiModelTier : byte
{
    /// <summary>A large model.</summary>
    Large = 0,

    /// <summary>A small model, typically a local one with a few billion parameters.</summary>
    Small = 1,
}

/// <summary>What a model can do, as the assistant plans for it.</summary>
/// <param name="ContextWindow">Tokens the model reads at once.</param>
/// <param name="MaxTools">Tools offered at once.</param>
/// <param name="ToolCalling">How it calls tools.</param>
/// <param name="Tier">Large or small.</param>
/// <param name="Family">The family the values came from, or null when they are the defaults.</param>
public sealed record AiModelProfile(int ContextWindow, int MaxTools, AiToolCalling ToolCalling, AiModelTier Tier, string Family)
{
    /// <summary>Tool count of a small model: the core tools and one group.</summary>
    public const int SmallMaxTools = 8;

    /// <summary>The share of the context window a conversation may fill before it is summarized.</summary>
    public int CompactAt(int configured) => Math.Max(4_000, Math.Min(configured, (int)(ContextWindow * 0.6)));
}

/// <summary>
/// Ready values for known model families; a connection can override each of them. A model whose family is unknown gets
/// values that assume little: a 32K window, native tool calls and a large tier.
/// </summary>
public static partial class ModelProfiles
{
    private sealed record Family(string Name, Regex Pattern, int ContextWindow, AiModelTier Tier, AiToolCalling ToolCalling = AiToolCalling.Native);

    // The first match wins, so the narrower patterns come first.
    private static readonly Family[] _families =
    [
        new("Claude", Claude(), 200_000, AiModelTier.Large),
        new("GPT small", GptSmall(), 128_000, AiModelTier.Small),
        new("GPT", Gpt(), 128_000, AiModelTier.Large),
        new("Gemini flash-lite", GeminiLite(), 1_000_000, AiModelTier.Small),
        new("Gemini", Gemini(), 1_000_000, AiModelTier.Large),
        new("Llama small", LlamaSmall(), 128_000, AiModelTier.Small),
        new("Llama", Llama(), 128_000, AiModelTier.Large),
        new("Qwen small", QwenSmall(), 32_000, AiModelTier.Small),
        new("Qwen", Qwen(), 128_000, AiModelTier.Large),
        new("Mistral small", MistralSmall(), 32_000, AiModelTier.Small),
        new("Mistral", Mistral(), 128_000, AiModelTier.Large),
        new("DeepSeek", DeepSeek(), 128_000, AiModelTier.Large),
        new("Phi", Phi(), 16_000, AiModelTier.Small, AiToolCalling.Json),
        new("Gemma", Gemma(), 32_000, AiModelTier.Small, AiToolCalling.Json),
    ];

    /// <summary>The profile of a model, with the connection's own values in place of the ready ones.</summary>
    public static AiModelProfile For(string model, int? contextWindow = null, int? maxTools = null, AiToolCalling? toolCalling = null, AiModelTier? tier = null)
    {
        var family = _families.FirstOrDefault(f => f.Pattern.IsMatch(model ?? string.Empty));
        var resolvedTier = tier ?? family?.Tier ?? AiModelTier.Large;

        return new AiModelProfile(contextWindow is > 0 ? contextWindow.Value : family?.ContextWindow ?? 32_000,
                                  maxTools is > 0 ? maxTools.Value : resolvedTier == AiModelTier.Small ? AiModelProfile.SmallMaxTools : 40,
                                  toolCalling ?? family?.ToolCalling ?? AiToolCalling.Native,
                                  resolvedTier,
                                  family?.Name);
    }

    [GeneratedRegex("claude", RegexOptions.IgnoreCase)] private static partial Regex Claude();
    [GeneratedRegex(@"gpt.*(mini|nano)|o\d+-mini", RegexOptions.IgnoreCase)] private static partial Regex GptSmall();
    [GeneratedRegex(@"gpt|^o\d", RegexOptions.IgnoreCase)] private static partial Regex Gpt();
    [GeneratedRegex(@"gemini.*lite", RegexOptions.IgnoreCase)] private static partial Regex GeminiLite();
    [GeneratedRegex("gemini", RegexOptions.IgnoreCase)] private static partial Regex Gemini();
    [GeneratedRegex(@"llama.*[^\d](1|3|8|11)b", RegexOptions.IgnoreCase)] private static partial Regex LlamaSmall();
    [GeneratedRegex("llama", RegexOptions.IgnoreCase)] private static partial Regex Llama();
    [GeneratedRegex(@"qwen.*[^\d](0\.5|1\.5|1\.7|3|4|7|8|14)b", RegexOptions.IgnoreCase)] private static partial Regex QwenSmall();
    [GeneratedRegex("qwen", RegexOptions.IgnoreCase)] private static partial Regex Qwen();
    [GeneratedRegex(@"ministral|mistral.*(7b|small|nemo)", RegexOptions.IgnoreCase)] private static partial Regex MistralSmall();
    [GeneratedRegex("mistral|mixtral|codestral", RegexOptions.IgnoreCase)] private static partial Regex Mistral();
    [GeneratedRegex("deepseek", RegexOptions.IgnoreCase)] private static partial Regex DeepSeek();
    [GeneratedRegex(@"\bphi", RegexOptions.IgnoreCase)] private static partial Regex Phi();
    [GeneratedRegex("gemma", RegexOptions.IgnoreCase)] private static partial Regex Gemma();
}
