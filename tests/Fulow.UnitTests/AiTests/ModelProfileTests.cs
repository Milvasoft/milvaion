using FluentAssertions;
using Fulow.Ai;
using System.Runtime.CompilerServices;
using Xunit;

namespace Fulow.UnitTests.AiTests;

[Trait("AI Unit Tests", "Model profiles and tool calls through JSON answers.")]
public class ModelProfileTests
{
    [Theory]
    [InlineData("claude-sonnet-5-5", 200_000, AiModelTier.Large, AiToolCalling.Native)]
    [InlineData("gpt-5-mini", 128_000, AiModelTier.Small, AiToolCalling.Native)]
    [InlineData("llama3.1:8b", 128_000, AiModelTier.Small, AiToolCalling.Native)]
    [InlineData("llama3.3:70b", 128_000, AiModelTier.Large, AiToolCalling.Native)]
    [InlineData("qwen2.5:7b-instruct", 32_000, AiModelTier.Small, AiToolCalling.Native)]
    [InlineData("phi3:mini", 16_000, AiModelTier.Small, AiToolCalling.Json)]
    [InlineData("gemma2:9b", 32_000, AiModelTier.Small, AiToolCalling.Json)]
    [InlineData("my-own-model", 32_000, AiModelTier.Large, AiToolCalling.Native)]
    public void For_ShouldKnowTheFamilies(string model, int window, AiModelTier tier, AiToolCalling calling)
    {
        var profile = ModelProfiles.For(model);

        profile.ContextWindow.Should().Be(window);
        profile.Tier.Should().Be(tier);
        profile.ToolCalling.Should().Be(calling);
        profile.MaxTools.Should().Be(tier == AiModelTier.Small ? AiModelProfile.SmallMaxTools : 40);
    }

    [Fact]
    public void For_ShouldTakeTheConnectionsOwnValues()
    {
        var profile = ModelProfiles.For("claude-sonnet-5-5", contextWindow: 50_000, maxTools: 12, toolCalling: AiToolCalling.Json, tier: AiModelTier.Small);

        profile.Should().Be(new AiModelProfile(50_000, 12, AiToolCalling.Json, AiModelTier.Small, "Claude"));
        profile.CompactAt(100_000).Should().Be(30_000);
        ModelProfiles.For("claude").CompactAt(100_000).Should().Be(100_000);
    }

    [Fact]
    public void Rewrite_ShouldDescribeTheTools_AndWriteEarlierCallsAsText()
    {
        var request = new AiCompletionRequest
        {
            SystemPrompt = "Be helpful.",
            Tools = [new AiToolDefinition("list_jobs", "Lists jobs.", """{"type":"object"}""")],
            Messages =
            [
                new AiMessage { Role = AiMessageRole.User, Text = "jobs?" },
                new AiMessage { Role = AiMessageRole.Assistant, ToolCalls = [new AiToolCall("1", "list_jobs", """{"page":1}""")] },
                new AiMessage { Role = AiMessageRole.Tool, ToolResults = [new AiToolResult("1", "list_jobs", "[a, b]", false)] },
            ]
        };

        var rewritten = JsonToolCalls.Rewrite(request);

        rewritten.Tools.Should().BeEmpty();
        rewritten.JsonOutput.Should().BeTrue();
        rewritten.SystemPrompt.Should().StartWith("Be helpful.").And.Contain("- list_jobs: Lists jobs.").And.Contain("\"tool_calls\"");
        rewritten.Messages.Should().OnlyContain(m => m.ToolCalls.Count == 0 && m.ToolResults.Count == 0);
        rewritten.Messages[1].Text.Should().Contain("\"name\":\"list_jobs\"").And.Contain("\"page\":1");
        rewritten.Messages[2].Role.Should().Be(AiMessageRole.User);
        rewritten.Messages[2].Text.Should().Contain("<tool-result name=\"list_jobs\"").And.Contain("[a, b]");
    }

    [Theory]
    [InlineData("""{"tool_calls":[{"name":"list_jobs","arguments":{"page":2}}]}""", "list_jobs", null)]
    [InlineData("```json\n{\"tool_calls\":[{\"name\":\"get_job\",\"arguments\":{}}]}\n```", "get_job", null)]
    [InlineData("""{"text":"Two jobs."}""", null, "Two jobs.")]
    [InlineData("Not JSON at all", null, "Not JSON at all")]
    public void Read_ShouldTurnTheJsonIntoCallsOrText(string answer, string tool, string text)
    {
        var read = JsonToolCalls.Read(new AiCompletion { Text = answer, StopReason = "end" }, []);

        if (tool != null)
        {
            read.ToolCalls.Should().ContainSingle().Which.Name.Should().Be(tool);
            read.StopReason.Should().Be("tool_use");
        }
        else
        {
            read.ToolCalls.Should().BeEmpty();
            read.Text.Should().Be(text);
        }
    }

    [Fact]
    public async Task Client_ShouldUseJsonOnlyWhenTheConnectionSaysSo_AndThereAreTools()
    {
        var provider = new Recorder { Answer = """{"tool_calls":[{"name":"list_jobs","arguments":{}}]}""" };
        var client = new AiClient([provider]);
        var tools = new[] { new AiToolDefinition("list_jobs", "Lists jobs.", """{"type":"object"}""") };

        var json = await client.CompleteAsync(new AiProviderConfig { Type = AiProviderType.OpenAI, DefaultModel = "m", ToolCalling = AiToolCalling.Json }, new AiCompletionRequest { Prompt = "x", Tools = tools });
        json.ToolCalls.Should().ContainSingle().Which.Name.Should().Be("list_jobs");
        provider.Last.Tools.Should().BeEmpty();
        provider.Last.JsonOutput.Should().BeTrue();

        await client.CompleteAsync(new AiProviderConfig { Type = AiProviderType.OpenAI, DefaultModel = "m", ToolCalling = AiToolCalling.Json }, new AiCompletionRequest { Prompt = "x" });
        provider.Last.JsonOutput.Should().BeFalse("without tools there is nothing to call");

        await client.CompleteAsync(new AiProviderConfig { Type = AiProviderType.OpenAI, DefaultModel = "m" }, new AiCompletionRequest { Prompt = "x", Tools = tools });
        provider.Last.Tools.Should().HaveCount(1);

        var events = new List<AiStreamEvent>();
        await foreach (var e in client.StreamAsync(new AiProviderConfig { Type = AiProviderType.OpenAI, DefaultModel = "m", ToolCalling = AiToolCalling.Json }, new AiCompletionRequest { Prompt = "x", Tools = tools }))
            events.Add(e);
        events.Last().Completion.ToolCalls.Should().ContainSingle();
    }

    private sealed class Recorder : IAiProvider
    {
        public string Answer { get; set; }
        public AiCompletionRequest Last { get; private set; }
        public AiProviderType Type => AiProviderType.OpenAI;

        public Task<AiCompletion> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken)
        {
            Last = request;
            return Task.FromResult(new AiCompletion { Text = Answer, StopReason = "end" });
        }

        public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiCompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Last = request;
            await Task.Yield();
            yield return new AiStreamEvent { Completion = new AiCompletion { Text = Answer, StopReason = "end" } };
        }
    }
}
