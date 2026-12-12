using FluentAssertions;
using Milvaion.Application.Workflows;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

[Trait("Workflows", "Agent tool kinds are saved as names.")]
public class WorkflowAgentToolKindTests
{
    [Theory]
    [InlineData("0", "Job")]
    [InlineData("1", "Workflow")]
    [InlineData("2", "Mcp")]
    [InlineData("3", "KnowledgeBase")]
    [InlineData("\"knowledgebase\"", "KnowledgeBase")]
    [InlineData("\" mcp \"", "Mcp")]
    [InlineData("\"3\"", "KnowledgeBase")]
    [InlineData("\"Job\"", "Job")]
    public void WithToolKindNames_ShouldWriteTheName_HoweverTheKindWasSent(string kind, string expected)
    {
        var config = JsonNode.Parse($$"""{ "connection": "c", "tools": [ { "kind": {{kind}}, "name": "t" } ] }""")!.AsObject();

        WorkflowAgents.WithToolKindNames(config)["tools"]![0]!["kind"]!.GetValue<string>().Should().Be(expected);
    }

    [Theory]
    [InlineData("9")]
    [InlineData("\"robot\"")]
    [InlineData("true")]
    public void WithToolKindNames_ShouldLeaveAnUnknownKind_ForTheCheckToReport(string kind)
    {
        var config = JsonNode.Parse($$"""{ "tools": [ { "kind": {{kind}}, "name": "t" } ] }""")!.AsObject();

        WorkflowAgents.WithToolKindNames(config)["tools"]![0]!["kind"]!.ToJsonString().Should().Be(kind);
    }

    [Fact]
    public void WithToolKindNames_ShouldTakeAConfigurationWithoutTools()
    {
        WorkflowAgents.WithToolKindNames(null).Should().BeNull();
        WorkflowAgents.WithToolKindNames(new JsonObject { ["connection"] = "c" })!.ToJsonString().Should().Be("""{"connection":"c"}""");
    }
}
