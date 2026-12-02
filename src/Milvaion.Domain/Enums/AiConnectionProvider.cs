namespace Milvaion.Domain.Enums;

/// <summary>
/// Which API an AI connection talks to. The values match <c>Milvaion.Ai.AiProviderType</c>.
/// </summary>
public enum AiConnectionProvider
{
    /// <summary>Anthropic Claude.</summary>
    Anthropic = 0,

    /// <summary>OpenAI.</summary>
    OpenAI = 1,

    /// <summary>Google Gemini.</summary>
    Gemini = 2,

    /// <summary>An OpenAI-compatible API at its own base URL.</summary>
    OpenAICompatible = 3
}
