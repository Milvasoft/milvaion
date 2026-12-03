namespace Milvaion.Application.Features.Ai.Usage;

/// <summary>
/// Cost of an AI call.
/// </summary>
public static class AiCost
{
    /// <summary>
    /// The cost, or null when a token count or a price is unknown. Unknown is never zero.
    /// </summary>
    public static decimal? Calculate(long? inputTokens, long? outputTokens, decimal? inputPricePerMillion, decimal? outputPricePerMillion)
        => inputTokens is { } input && outputTokens is { } output && inputPricePerMillion is { } inputPrice && outputPricePerMillion is { } outputPrice
            ? ((input * inputPrice) + (output * outputPrice)) / 1_000_000m
            : null;

    /// <summary>Most tokens a call can report that are taken as true.</summary>
    public const long MaxTokens = 1_000_000_000_000;

    /// <summary>
    /// A reported token count, or null when it cannot be true: a server can report anything, and a negative count would
    /// lower what is spent.
    /// </summary>
    public static long? Plausible(long? tokens) => tokens is >= 0 and < MaxTokens ? tokens : null;
}
