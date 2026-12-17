using FluentAssertions;
using Fulow.Ai;
using System.Text.Json;

namespace Fulow.UnitTests.AiTests;

/// <summary>
/// Reasoning blocks are signed for the system prompt of their turn; the assistant rebuilds that prompt every turn.
/// </summary>
[Trait("Application Unit Tests", "Anthropic reasoning blocks across turns.")]
public class AnthropicReasoningTests
{
    private static AiCompletionRequest Request(params AiMessage[] messages) => new() { Model = "m", MaxTokens = 100, SystemPrompt = "s", Messages = messages };

    // A block made under the request's system prompt and tools, or under the binding given.
    private static AiMessage Assistant(string signature, string text, string binding = null) => new()
    {
        Role = AiMessageRole.Assistant,
        ProviderContent = new AiProviderContent(AiProviderType.Anthropic,
            $$"""[{"type":"thinking","thinking":"plan","signature":"{{signature}}","binding":"{{binding ?? AnthropicAiProvider.Binding(Request())}}"},{"type":"text","text":"{{text}}"}]""")
    };

    private static string Sent(params AiMessage[] messages) => Sent(Request(messages));

    private static string Sent(AiCompletionRequest request) => JsonSerializer.Serialize(AnthropicAiProvider.BuildParameters(request).Messages);

    [Fact]
    public void ReasoningOfTheTurnInProgress_ShouldBeLeftOut_WhenTheToolsChangedSinceItWasMade()
    {
        // find_tools loaded more tools after the block was made: Anthropic refuses it under the new list.
        var request = Request(new AiMessage { Role = AiMessageRole.User, Text = "add a button" }, Assistant("sig-before", "loading tools")) with
        {
            Tools = [new AiToolDefinition("update_app", "d", "{\"type\":\"object\"}")]
        };

        Sent(request).Should().NotContain("sig-before").And.Contain("loading tools");
    }

    [Fact]
    public void Reasoning_ShouldBeLeftOut_WhenItCarriesNoBinding()
    {
        var unmarked = new AiMessage { Role = AiMessageRole.Assistant, ProviderContent = new AiProviderContent(AiProviderType.Anthropic, """[{"type":"thinking","thinking":"x","signature":"sig-old"},{"type":"text","text":"t"}]""") };

        Sent(new AiMessage { Role = AiMessageRole.User, Text = "q" }, unmarked).Should().NotContain("sig-old");
    }

    [Fact]
    public void Completion_ShouldMarkReasoningWithTheRequestsBinding()
    {
        AnthropicAiProvider.Binding(Request()).Should().NotBe(AnthropicAiProvider.Binding(Request() with { SystemPrompt = "other" }));
        AnthropicAiProvider.Binding(Request()).Should().Be(AnthropicAiProvider.Binding(Request()));
    }

    [Fact]
    public void ReasoningOfEarlierTurns_ShouldBeLeftOut_AndTheTurnInProgressShouldKeepIt()
    {
        var sent = Sent(new AiMessage { Role = AiMessageRole.User, Text = "first" },
                        Assistant("sig-old", "answer one"),
                        new AiMessage { Role = AiMessageRole.User, Text = "second" },
                        Assistant("sig-new", "calling a tool"));

        sent.Should().NotContain("sig-old").And.Contain("answer one");
        sent.Should().Contain("sig-new");
    }

    [Fact]
    public void ATurnThatHeldOnlyReasoning_ShouldNotBeSentEmpty()
    {
        var sent = Sent(new AiMessage { Role = AiMessageRole.User, Text = "first" },
                        new AiMessage { Role = AiMessageRole.Assistant, ProviderContent = new AiProviderContent(AiProviderType.Anthropic, """[{"type":"thinking","thinking":"x","signature":"sig"}]""") },
                        new AiMessage { Role = AiMessageRole.User, Text = "second" });

        sent.Should().NotContain("sig").And.Contain("\"type\":\"text\"");
    }
}
