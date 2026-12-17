using FluentAssertions;
using Fulow.Ai;
using Fulow.Application.Features.Ai.Usage;
using Fulow.Domain.Enums;
using System.Text.Json;

namespace Fulow.UnitTests.AiTests;

/// <summary>
/// The prompt cache: where Anthropic requests are marked, and what cached tokens cost.
/// </summary>
[Trait("Application Unit Tests", "Prompt cache marks and cache prices.")]
public class PromptCacheTests
{
    private static readonly AiToolDefinition[] _tools =
    [
        new("get_job", "Gets a job.", """{"type":"object","properties":{"id":{"type":"string"}}}"""),
        new("list_jobs", "Lists jobs.", """{"type":"object","properties":{}}"""),
    ];

    private static AiCompletionRequest Request(AiCachePolicy cache = AiCachePolicy.Default, params AiMessage[] messages) => new()
    {
        Model = "m",
        MaxTokens = 100,
        SystemPrompt = "instructions",
        Tools = _tools,
        Cache = cache,
        Messages = messages.Length == 0 ? [new AiMessage { Role = AiMessageRole.User, Text = "hi" }] : messages,
    };

    private static string Json(object value) => JsonSerializer.Serialize(value);

    [Fact]
    public void Anthropic_ShouldMarkTheLastTool_TheSystemPrompt_AndTheConversation()
    {
        var parameters = AnthropicAiProvider.BuildParameters(Request());

        var tools = Json(parameters.Tools);
        tools.Split("ephemeral").Should().HaveCount(2, "only the last tool carries the mark");
        tools.IndexOf("ephemeral", StringComparison.Ordinal).Should().BeGreaterThan(tools.IndexOf("list_jobs", StringComparison.Ordinal));

        Json(parameters.System).Should().Contain("ephemeral").And.Contain("instructions");
        parameters.CacheControl.Should().NotBeNull("the top-level mark moves with the conversation");
    }

    [Fact]
    public void Anthropic_ShouldMarkNothing_WhenTheCacheIsOff()
    {
        var parameters = AnthropicAiProvider.BuildParameters(Request(AiCachePolicy.Off));

        Json(parameters.Tools).Should().NotContain("ephemeral");
        Json(parameters.System).Should().NotContain("ephemeral");
        parameters.CacheControl.Should().BeNull();
    }

    [Fact]
    public void Anthropic_ShouldAskForTheHourLongCache_WhenTheCacheIsLong()
    {
        Json(AnthropicAiProvider.CacheControl(AiCachePolicy.Long)).Should().Contain("1h");
        Json(AnthropicAiProvider.CacheControl(AiCachePolicy.Default)).Should().NotContain("1h");
    }

    [Fact]
    public void Anthropic_TheStartOfTheRequest_ShouldNotChange_AsTheConversationGrows()
    {
        var first = AnthropicAiProvider.BuildParameters(Request(AiCachePolicy.Default, new AiMessage { Role = AiMessageRole.User, Text = "one" }));
        var later = AnthropicAiProvider.BuildParameters(Request(AiCachePolicy.Default,
            new AiMessage { Role = AiMessageRole.User, Text = "one" },
            new AiMessage { Role = AiMessageRole.Assistant, Text = "answer" },
            new AiMessage { Role = AiMessageRole.User, Text = "two" }));

        Json(later.Tools).Should().Be(Json(first.Tools));
        Json(later.System).Should().Be(Json(first.System));
        Json(later.Messages[0]).Should().Be(Json(first.Messages[0]));
    }

    [Fact]
    public void Anthropic_ShouldKeepEarlierReasoning_OnlyWhenTheSystemPromptIsStable()
    {
        AiMessage Thinking(string signature) => new()
        {
            Role = AiMessageRole.Assistant,
            ProviderContent = new AiProviderContent(AiProviderType.Anthropic, $$"""[{"type":"thinking","thinking":"plan","signature":"{{signature}}","binding":"{{AnthropicAiProvider.Binding(Request(AiCachePolicy.Default))}}"},{"type":"text","text":"ok"}]""")
        };

        AiMessage[] conversation = [new() { Role = AiMessageRole.User, Text = "one" }, Thinking("sig-old"), new() { Role = AiMessageRole.User, Text = "two" }];

        Json(AnthropicAiProvider.BuildParameters(Request(AiCachePolicy.Default, conversation)).Messages).Should().NotContain("sig-old");
        Json(AnthropicAiProvider.BuildParameters(Request(AiCachePolicy.Default, conversation) with { StableSystemPrompt = true }).Messages).Should().Contain("sig-old");
    }

    [Fact]
    public void Cost_ShouldPriceCachedTokensWithTheirOwnPrices()
    {
        // 1000 input of which 600 read and 100 written, 50 output; input 10, output 20, read 1, write 12.5 a million.
        AiCost.Calculate(1000, 50, 10m, 20m, 600, 100, 1m, 12.5m).Should().Be((300 * 10m + 600 * 1m + 100 * 12.5m + 50 * 20m) / 1_000_000m);
    }

    [Fact]
    public void Cost_ShouldUseTheInputPrice_WhenThereIsNoCachePrice()
    {
        AiCost.Calculate(1000, 50, 10m, 20m, 600, 100, null, null).Should().Be(AiCost.Calculate(1000, 50, 10m, 20m));
    }

    [Fact]
    public void Cost_ShouldNotLetCacheCountsLowerItBelowZero()
    {
        // A server that reports more cached tokens than input tokens.
        AiCost.Calculate(100, 0, 10m, 20m, 500, 500, 1m, 12.5m).Should().Be(100 * 1m / 1_000_000m);
    }

    [Fact]
    public void CachePrices_ShouldBeAnthropicsShares_UnlessTheConnectionSetsThem()
    {
        AiCost.CachePrices(AiConnectionProvider.Anthropic, 10m, null, null).Should().Be((1m, 12.5m));
        AiCost.CachePrices(AiConnectionProvider.Anthropic, 10m, 2m, 15m).Should().Be((2m, 15m));
        AiCost.CachePrices(AiConnectionProvider.OpenAI, 10m, null, null).Should().Be(((decimal?)null, (decimal?)null));
        AiCost.CachePrices(AiConnectionProvider.Anthropic, null, null, null).Should().Be(((decimal?)null, (decimal?)null));
    }
}
