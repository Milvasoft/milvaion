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
}
