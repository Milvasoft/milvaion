using FluentAssertions;
using Milvaion.Ai;
using System.Text.Json;

namespace Milvaion.UnitTests.AiTests;

/// <summary>
/// Reasoning blocks are signed for the system prompt of their turn; the assistant rebuilds that prompt every turn.
/// </summary>
[Trait("Application Unit Tests", "Anthropic reasoning blocks across turns.")]
public class AnthropicReasoningTests
{
    private static AiMessage Assistant(string signature, string text) => new()
    {
        Role = AiMessageRole.Assistant,
        ProviderContent = new AiProviderContent(AiProviderType.Anthropic,
            $$"""[{"type":"thinking","thinking":"plan","signature":"{{signature}}"},{"type":"text","text":"{{text}}"}]""")
    };

    private static string Sent(params AiMessage[] messages)
        => JsonSerializer.Serialize(AnthropicAiProvider.BuildParameters(new AiCompletionRequest { Model = "m", MaxTokens = 100, SystemPrompt = "s", Messages = messages }).Messages);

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
