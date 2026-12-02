using FluentAssertions;
using Milvaion.Application.Features.Workflows;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowTemplatesTests
{
    private static readonly Guid _runId = Guid.CreateVersion7();

    private static readonly WorkflowExpressionContext _context = new(_runId, new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc), key => key switch
    {
        "fetch" => new(WorkflowStepStatus.Completed, "{\"items\":[1,2],\"owner\":{\"Name\":\"Ada\"},\"note\":\"{{secret:stolen}}\"}"),
        "text" => new(WorkflowStepStatus.Completed, "plain text"),
        "failed" => new(WorkflowStepStatus.Failed, null, "boom"),
        "empty" => new(WorkflowStepStatus.Completed, " "),
        _ => null,
    });

    [Theory]
    [InlineData("{\"a\":1}", "{\"b\":\"{{ steps.fetch.result.items }}\"}", "{\"a\":1,\"b\":[1,2]}")]
    [InlineData("{\"o\":{\"x\":1,\"y\":2}}", "{\"o\":{\"x\":\"{{ steps.fetch.result.owner.name }}\"}}", "{\"o\":{\"x\":\"Ada\",\"y\":2}}")]
    [InlineData("{\"o\":[1,2,3]}", "{\"o\":[\"{{ 1 + 1 }}\"]}", "{\"o\":[2]}")]
    [InlineData("{\"o\":1}", "{\"o\":\"{{ steps.fetch.result.missing }}\"}", "{\"o\":null}")]
    [InlineData(null, "{\"t\":\"{{ steps.text.result }}\",\"e\":\"{{ steps.empty.result }}\"}", "{\"t\":\"plain text\",\"e\":null}")]
    [InlineData("", "{\"s\":\"{{ steps.failed.status }}: {{ steps.failed.error }}\"}", "{\"s\":\"Failed: boom\"}")]
    [InlineData("{}", "{\"r\":\"{{ run.startedAt }}\"}", "{\"r\":\"2026-12-02T09:00:00.000Z\"}")]
    [InlineData("{}", "{\"p\":\"Bearer {{secret:token}}\",\"{{ x }}\":1}", "{\"p\":\"Bearer {{secret:token}}\",\"{{ x }}\":1}")]
    public void ApplyInput_ShouldMergeTheEvaluatedInput(string jobData, string input, string expected)
    {
        var result = WorkflowTemplates.ApplyInput(jobData, JsonNode.Parse(input), _context, DateTimeOffset.UtcNow);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(result), JsonNode.Parse(expected)), result);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    public void ApplyInput_WithoutInput_ShouldReturnTheJobData(string input)
        => WorkflowTemplates.ApplyInput("not json", JsonNode.Parse(input), _context, DateTimeOffset.UtcNow).Should().Be("not json");

    [Theory]
    [InlineData("{}", "[]", "Input: ")]
    [InlineData("[1]", "{\"a\":1}", "Input: ")]
    [InlineData("not json", "{\"a\":1}", "Input: ")]
    [InlineData("{\"a\":1,\"a\":2}", "{\"a\":1}", "Input: ")]
    [InlineData("{}", "{\"a\":{\"b\":\"{{ 1 / 0 }}\"}}", "Input.a.b: ")]
    [InlineData("{}", "{\"a\":[\"{{ steps.missing.result }}\"]}", "Input.a[0]: ")]
    [InlineData("{}", "{\"a\":\"{{ nope }}\"}", "Input.a: ")]
    [InlineData("{}", "{\"a\":\"{{ steps.fetch.result.note }}\"}", "Input.a: ")]
    [InlineData("{}", "{\"a\":\"{{ steps.fetch.result }}\"}", "Input.a: ")]
    [InlineData("{}", "{\"a\":[{\"b\":\"x {{ steps.fetch.result.note }} y\"}]}", "Input.a[0].b: ")]
    [InlineData("{}", "{\"a\":\"{{ fromJson(toJson(steps.fetch.result)) }}\"}", "Input.a: ")]
    [InlineData("{}", "{\"a\":\"{{ '{' + '{secret:' + steps.text.status + '}' + '}' }}\"}", "Input.a: ")]
    [InlineData("{}", "{\"a\":\"{{secret:token}} {{ steps.fetch.result.note }}\"}", "Input.a: ")]
    public void ApplyInput_ThatCannotBeApplied_ShouldSayWhere(string jobData, string input, string field)
    {
        var act = () => WorkflowTemplates.ApplyInput(jobData, JsonNode.Parse(input), _context, DateTimeOffset.UtcNow);

        act.Should().Throw<FormatException>().Which.Message.Should().StartWith(field).And.NotContain("stolen");
    }

    [Fact]
    public void Build_ShouldKeepKeysAndMakeMissingOnes()
    {
        var ids = new Dictionary<string, Guid> { ["1"] = Guid.CreateVersion7(), ["2"] = Guid.CreateVersion7() };

        var definition = WorkflowDefinitionBuilder.Build(
            [new() { TempId = "1", StepName = "Load", Key = "load" }, new() { TempId = "2", StepName = "Load", NodeType = WorkflowNodeType.Merge, Input = new JsonObject { ["x"] = 1 } }],
            [new() { SourceTempId = "1", TargetTempId = "2", SourcePort = "" }, new() { SourceTempId = "1", TargetTempId = "unknown" }],
            ids, null, null);

        definition.SchemaVersion.Should().Be(WorkflowDefinition.CurrentSchemaVersion);
        definition.Steps.Select(s => s.Key).Should().Equal("load", "load_2");
        definition.Steps[1].Input.Should().BeNull("only Task steps have input");
        definition.Edges.Should().ContainSingle().Which.SourcePort.Should().BeNull();
    }

    [Fact]
    public void AreEqual_ShouldIgnoreOrder()
    {
        var first = new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Config = new JsonObject { ["a"] = 1, ["b"] = 2 } };
        var second = new WorkflowStepDefinition { Id = Guid.CreateVersion7() };
        var firstAgain = new WorkflowStepDefinition { Id = first.Id, Config = new JsonObject { ["b"] = 2, ["a"] = 1 } };

        WorkflowDefinitionBuilder.AreEqual(new() { Steps = [first, second] }, new() { Steps = [second, firstAgain] }).Should().BeTrue();
        WorkflowDefinitionBuilder.AreEqual(new() { Steps = [first] }, new() { Steps = [second] }).Should().BeFalse();
        WorkflowDefinitionBuilder.AreEqual(null, new()).Should().BeTrue();
    }
}
