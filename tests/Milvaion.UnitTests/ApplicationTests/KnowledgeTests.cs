using FluentAssertions;
using Milvaion.Ai;
using Milvaion.Application.Features.Ai.Agents;
using Milvaion.Application.Knowledge;
using Milvaion.Application.Workflows;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests;

/// <summary>
/// Knowledge bases: chunking, vectors, the knowledge node and the agent settings that use them.
/// </summary>
[Trait("Application Unit Tests", "Knowledge base unit tests.")]
public class KnowledgeTests
{
    [Fact]
    public void Split_ShouldKeepShortTextWhole()
    {
        KnowledgeChunker.Split("Kısa bir metin.", 1000, 150).Should().Equal("Kısa bir metin.");
    }

    [Fact]
    public void Split_ShouldReturnNothingForEmptyText()
    {
        KnowledgeChunker.Split("   \n  ", 1000, 150).Should().BeEmpty();
    }

    [Fact]
    public void Split_ShouldBreakAtParagraphsAndStayWithinTheSize()
    {
        var paragraphs = Enumerable.Range(0, 30).Select(i => $"Paragraph {i}. " + string.Join(' ', Enumerable.Repeat("word", 40)));
        var text = string.Join("\n\n", paragraphs);

        var chunks = KnowledgeChunker.Split(text, 500, 50);

        chunks.Should().HaveCountGreaterThan(1);
        chunks.Should().OnlyContain(c => c.Length <= 500);
        chunks.Skip(1).Should().OnlyContain(c => c.Length > 0);
        // Every paragraph start is in some chunk.
        Enumerable.Range(0, 30).Should().OnlyContain(i => chunks.Any(c => c.Contains($"Paragraph {i}.")));
    }

    [Fact]
    public void Split_ShouldRepeatTheOverlap()
    {
        var text = string.Join(' ', Enumerable.Range(0, 400).Select(i => $"w{i}"));

        var chunks = KnowledgeChunker.Split(text, 300, 60);

        for (var i = 1; i < chunks.Count; i++)
        {
            var firstWord = chunks[i].Split(' ')[0];
            chunks[i - 1].Should().Contain(firstWord);
        }
    }

    [Fact]
    public void Split_ShouldCutTextWithoutBreaks()
    {
        var chunks = KnowledgeChunker.Split(new string('x', 2500), 1000, 0);

        chunks.Should().HaveCount(3);
        string.Concat(chunks).Length.Should().Be(2500);
    }

    [Fact]
    public void Similarity_ShouldBeOneForTheSameDirection()
    {
        var a = AiVectors.Normalize([1, 2, 3]);
        var b = AiVectors.Normalize([2, 4, 6]);

        AiVectors.Similarity(a, b).Should().BeApproximately(1, 1e-5f);
        AiVectors.Similarity(a, AiVectors.Normalize([-1, -2, -3])).Should().BeApproximately(-1, 1e-5f);
        AiVectors.Similarity(a, [1, 2]).Should().Be(0);
    }

    [Fact]
    public void Normalize_ShouldGiveUnitLength()
    {
        var vector = AiVectors.Normalize(Enumerable.Range(1, 100).Select(i => (float)i).ToArray());

        Math.Sqrt(vector.Sum(v => (double)v * v)).Should().BeApproximately(1, 1e-5);
    }

    [Theory]
    [InlineData("""{"operation":"search","knowledgeBase":"faq","query":"{{ input.q }}","topK":5}""")]
    [InlineData("""{"operation":"add","knowledgeBase":"faq","documentName":"a.md","text":"hello"}""")]
    [InlineData("""{"operation":"add","knowledgeBase":"faq","documentName":"a.md","file":"{{ steps.f.result.ref }}"}""")]
    [InlineData("""{"operation":"delete","knowledgeBase":"faq","documentName":"a.md"}""")]
    [InlineData("""{"operation":"Search","knowledgeBase":"faq","query":"x","topK":3.0}""")]
    public void Validate_ShouldAcceptValidNodes(string json)
    {
        var act = () => WorkflowKnowledgeNodes.Validate(JsonNode.Parse(json)!.AsObject());

        act.Should().NotThrow();
    }

    [Theory]
    [InlineData("""{"operation":"upsert","knowledgeBase":"faq"}""", "Config.operation")]
    [InlineData("""{"operation":"search","query":"x"}""", "Config.knowledgeBase")]
    [InlineData("""{"operation":"search","knowledgeBase":"faq"}""", "Config.query")]
    [InlineData("""{"operation":"search","knowledgeBase":"faq","query":"x","topK":500}""", "Config.topK")]
    [InlineData("""{"operation":"search","knowledgeBase":"faq","query":"x","topK":2.5}""", "Config.topK")]
    [InlineData("""{"operation":"search","knowledgeBase":"faq","query":"x","minScore":2}""", "Config.minScore")]
    [InlineData("""{"operation":"add","knowledgeBase":"faq","text":"x"}""", "Config.documentName")]
    [InlineData("""{"operation":"add","knowledgeBase":"faq","documentName":"a"}""", "Config.text")]
    [InlineData("""{"operation":"delete","knowledgeBase":"faq"}""", "Config.documentName")]
    public void Validate_ShouldRefuseInvalidNodes(string json, string field)
    {
        var act = () => WorkflowKnowledgeNodes.Validate(JsonNode.Parse(json)!.AsObject());

        act.Should().Throw<FormatException>().Where(e => e.Message.StartsWith(field));
    }

    [Fact]
    public void Serialize_ShouldRoundTripTheRequest()
    {
        var request = new WorkflowKnowledgeRequest { Operation = "search", KnowledgeBase = "faq", Query = "q", TopK = 3, MinScore = 0.4, WorkflowId = Guid.NewGuid() };

        WorkflowKnowledgeNodes.Read(WorkflowKnowledgeNodes.Serialize(request)).Should().BeEquivalentTo(request);
    }

    [Fact]
    public void Context_ShouldJoinTheResults()
    {
        var context = WorkflowKnowledgeNodes.Context([("a.md", "first"), ("b.md", "second")]);

        context.Should().Contain("[a.md]").And.Contain("first").And.Contain("---").And.Contain("[b.md]");
    }

    [Fact]
    public void NeedsApproval_ShouldLetKnowledgeSearchesRunWithoutAList()
    {
        var config = new AgentStepConfig
        {
            Tools = [new AgentToolConfig { Kind = AgentToolKind.KnowledgeBase, Name = "search_faq", KnowledgeBase = "faq" },
                     new AgentToolConfig { Kind = AgentToolKind.Job, Name = "refund", Id = Guid.NewGuid() }],
        };

        config.NeedsApproval("search_faq").Should().BeFalse();
        config.NeedsApproval("refund").Should().BeTrue();
        (config with { ApproveTools = ["*"] }).NeedsApproval("search_faq").Should().BeTrue();
        (config with { ApproveTools = [] }).NeedsApproval("refund").Should().BeFalse();
    }

    [Theory]
    [InlineData("session", 20, 30, true)]
    [InlineData("user.id", 2, 365, true)]
    [InlineData("bad key!", 20, 30, false)]
    [InlineData("session", 1, 30, false)]
    [InlineData("session", 20, 0, false)]
    public void Check_ShouldValidateTheMemory(string keyField, int maxMessages, int ttlDays, bool valid)
    {
        var config = new AgentStepConfig
        {
            Connection = "ai",
            Model = "m",
            Instructions = "Answer.",
            Memory = new AgentMemoryConfig { KeyField = keyField, MaxMessages = maxMessages, TtlDays = ttlDays },
        };

        config.Check().Where(e => e.StartsWith("memory", StringComparison.OrdinalIgnoreCase)).Should().HaveCount(valid ? 0 : 1);
    }

    [Fact]
    public void Check_ShouldRequireTheKnowledgeBaseOfATool()
    {
        var config = new AgentStepConfig
        {
            Connection = "ai",
            Model = "m",
            Instructions = "Answer.",
            Tools = [new AgentToolConfig { Kind = AgentToolKind.KnowledgeBase, Name = "search_faq" }],
        };

        config.Check().Should().Contain(e => e.Contains("knowledgeBase", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CreateRequest_ShouldRefuseATopKThatIsNotWhole()
    {
        var config = JsonNode.Parse("""{"operation":"search","knowledgeBase":"faq","query":"x","topK":"2.5"}""")!.AsObject();

        var act = () => WorkflowKnowledgeNodes.CreateRequest(config, new WorkflowExpressionContext(Guid.NewGuid(), null, _ => null), DateTimeOffset.UtcNow, null);

        act.Should().Throw<FormatException>().Where(e => e.Message.StartsWith("Config.topK"));
    }

    [Fact]
    public void ReadConfig_ShouldGiveDefaultsForNullSettings()
    {
        var config = JsonNode.Parse("""
            {"connection":"ai","instructions":"Answer.","maxTurns":null,"maxTokens":null,"maxOutputTokens":null,"approveTools":null,
             "memory":{"keyField":"session","maxMessages":null,"ttlDays":null},
             "tools":[{"kind":3,"name":"search_faq","knowledgeBase":"faq","topK":null,"inputSchema":null}]}
            """)!.AsObject();

        var read = WorkflowAgents.ReadConfig(config);

        read.MaxTurns.Should().Be(10);
        read.MaxTokens.Should().Be(100_000);
        read.MaxOutputTokens.Should().Be(4096);
        read.Memory.MaxMessages.Should().Be(20);
        read.Memory.TtlDays.Should().Be(30);
        read.Tools[0].Kind.Should().Be(AgentToolKind.KnowledgeBase);
        WorkflowAgents.TryReadConfig(config).Memory.TtlDays.Should().Be(30);
        config["maxTurns"].Should().BeNull("the configuration itself is not changed");
        config.ContainsKey("maxTurns").Should().BeTrue();
    }
}
