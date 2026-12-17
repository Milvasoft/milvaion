namespace Fulow.Application.Features.Ai.Usage;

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

    /// <summary>
    /// The cost of a call that read from or wrote to the prompt cache. The cache counts are part of the input count and
    /// are priced with their own prices; the rest of the input with the input price.
    /// </summary>
    public static decimal? Calculate(long? inputTokens, long? outputTokens, decimal? inputPricePerMillion, decimal? outputPricePerMillion, long? cacheReadTokens, long? cacheWriteTokens, decimal? cacheReadPricePerMillion, decimal? cacheWritePricePerMillion)
    {
        // A count no provider reports (negative, absurdly large) leaves the cost unknown.
        if (Plausible(inputTokens) is not { } input || Plausible(outputTokens) is not { } output || inputPricePerMillion is not { } inputPrice || outputPricePerMillion is not { } outputPrice)
            return null;

        var read = Math.Clamp(Plausible(cacheReadTokens) ?? 0, 0, input);
        var written = Math.Clamp(Plausible(cacheWriteTokens) ?? 0, 0, input - read);

        return ((input - read - written) * inputPrice
                + read * (cacheReadPricePerMillion ?? inputPrice)
                + written * (cacheWritePricePerMillion ?? inputPrice)
                + output * outputPrice) / 1_000_000m;
    }

    /// <summary>Share of the input price Anthropic asks for tokens read from its cache.</summary>
    public const decimal AnthropicCacheReadShare = 0.1m;

    /// <summary>Share of the input price Anthropic asks for tokens written to its five minute cache.</summary>
    public const decimal AnthropicCacheWriteShare = 1.25m;

    /// <summary>
    /// The cache prices of a connection: its own when set; otherwise Anthropic's published shares of the input price for
    /// Anthropic, and null (the full input price) for the others, whose cache prices differ from model to model.
    /// </summary>
    public static (decimal? Read, decimal? Write) CachePrices(AiConnectionProvider provider, decimal? inputPricePerMillion, decimal? cachedInputPricePerMillion, decimal? cacheWritePricePerMillion)
    {
        var anthropic = provider == AiConnectionProvider.Anthropic && inputPricePerMillion is { } input;

        return (cachedInputPricePerMillion ?? (anthropic ? inputPricePerMillion * AnthropicCacheReadShare : null),
                cacheWritePricePerMillion ?? (anthropic ? inputPricePerMillion * AnthropicCacheWriteShare : null));
    }

    /// <summary>Most tokens a call can report that are taken as true.</summary>
    public const long MaxTokens = 1_000_000_000_000;

    /// <summary>
    /// A reported token count, or null when it cannot be true: a server can report anything, and a negative count would
    /// lower what is spent.
    /// </summary>
    public static long? Plausible(long? tokens) => tokens is >= 0 and < MaxTokens ? tokens : null;
}
