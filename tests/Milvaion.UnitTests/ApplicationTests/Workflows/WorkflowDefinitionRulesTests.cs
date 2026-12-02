using FluentAssertions;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Features.Workflows.UpdateWorkflow;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Types.Structs;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowDefinitionRulesTests
{
    // a -> gate -> later
    private static readonly List<CreateWorkflowEdgeDto> _edges =
    [
        new() { SourceTempId = "a", TargetTempId = "gate" },
        new() { SourceTempId = "gate", TargetTempId = "later", SourcePort = "true" },
    ];

    [Theory]
    [InlineData("{{ steps.load.result.count > 1 }}")]
    [InlineData(" {{ steps.load.status == 'Completed' && run.id != null }} ")]
    [InlineData("{{ true }}")]
    public void Condition_Valid_ShouldPass(string expression) => Validate(Config(expression)).Should().BeEmpty();

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"expression\": 5}")]
    [InlineData("{\"expression\": \" \"}")]
    [InlineData("{\"expression\": \"true\"}")]
    [InlineData("{\"expression\": \"{{ true }} {{ true }}\"}")]
    [InlineData("{\"expression\": \"x {{ true }}\"}")]
    [InlineData("{\"expression\": \"{{ 1 + }}\"}")]
    [InlineData("{\"expression\": \"{{ steps.missing.result }}\"}")]
    [InlineData("{\"expression\": \"{{ steps.later_step.result }}\"}")]
    [InlineData("{\"expression\": \"{{ steps.gate.result }}\"}")]
    [InlineData("{\"expression\": \"{{secret:db}}\"}")]
    public void Condition_Invalid_ShouldNameTheStepAndTheField(string config)
        => Validate(Json(config)).Should().ContainSingle().Which.Should().StartWith("Step 'Gate', Config.expression: ");

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"amount\":\"{{ steps.load.result.total }}\",\"deep\":[{\"x\":\"{{ input.id }}\"}],\"secret\":\"{{secret:db}}\",\"n\":1}")]
    public void Input_Valid_ShouldPass(string input) => Validate(Config("{{ true }}"), Node(input)).Should().BeEmpty();

    [Theory]
    [InlineData("[]", "Input: ")]
    [InlineData("\"text\"", "Input: ")]
    [InlineData("{\"a\":{\"b\":[1,\"{{ nope }}\"]}}", "Input.a.b[1]: ")]
    [InlineData("{\"a\":\"{{ steps.missing.result }}\"}", "Input.a: ")]
    [InlineData("{\"a\":\"{{ steps.later_step.result }}\"}", "Input.a: ")]
    public void Input_Invalid_ShouldNameTheStepAndTheField(string input, string field)
        => Validate(Config("{{ true }}"), Node(input)).Should().ContainSingle().Which.Should().StartWith($"Step 'Later', {field}");

    [Theory]
    [InlineData("Load")]
    [InlineData("1load")]
    [InlineData("load-it")]
    [InlineData("load\n")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void Key_Invalid_ShouldFail(string key)
        => WorkflowDefinitionRules.Validate([new() { TempId = "x", StepName = "X", Key = key }], []).Should().ContainSingle().Which.Should().StartWith("Step 'X', Key: ");

    [Fact]
    public void Key_UsedTwice_ShouldFail()
        => WorkflowDefinitionRules.Validate([new() { TempId = "x", StepName = "X", Key = "same" }, new() { TempId = "y", StepName = "Y", Key = "same" }], [])
                                  .Should().ContainSingle().Which.Should().StartWith("Step 'Y', Key: ");

    [Fact]
    public void NodeType_Unknown_ShouldFail()
        => WorkflowDefinitionRules.Validate([new() { TempId = "x", StepName = "X", NodeType = (WorkflowNodeType)99 }], []).Should().ContainSingle().Which.Should().StartWith("Step 'X', NodeType: ");

    [Fact]
    public void Validators_ShouldRejectABadCondition()
    {
        var steps = Steps(Config("nonsense"), null);

        new CreateWorkflowCommandValidator().Validate(new CreateWorkflowCommand { Name = "W", Steps = steps, Edges = _edges })
                                            .Errors.Should().Contain(e => e.ErrorMessage.StartsWith("Step 'Gate', Config.expression: "));

        new UpdateWorkflowCommandValidator().Validate(new UpdateWorkflowCommand
        {
            WorkflowId = Guid.CreateVersion7(),
            Steps = new UpdateProperty<List<CreateWorkflowStepDto>> { Value = steps, IsUpdated = true },
            Edges = new UpdateProperty<List<CreateWorkflowEdgeDto>> { Value = _edges, IsUpdated = true },
        }).Errors.Should().Contain(e => e.ErrorMessage.StartsWith("Step 'Gate', Config.expression: "));
    }

    private static List<string> Validate(JsonObject gateConfig, JsonNode laterInput = null) => WorkflowDefinitionRules.Validate(Steps(gateConfig, laterInput), _edges);

    private static JsonObject Config(string expression) => new() { ["expression"] = expression };

    private static JsonObject Json(string json) => Node(json) as JsonObject;

    private static JsonNode Node(string json) => json == null ? null : JsonNode.Parse(json);

    private static List<CreateWorkflowStepDto> Steps(JsonObject gateConfig, JsonNode laterInput) =>
    [
        new() { TempId = "a", StepName = "A", Key = "load", NodeType = WorkflowNodeType.Task, JobId = Guid.CreateVersion7() },
        new() { TempId = "gate", StepName = "Gate", Key = "gate", NodeType = WorkflowNodeType.Condition, Config = gateConfig },
        new() { TempId = "later", StepName = "Later", Key = "later_step", NodeType = WorkflowNodeType.Task, JobId = Guid.CreateVersion7(), Input = laterInput },
    ];
}
