using FluentAssertions;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Features.Workflows.UpdateWorkflow;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Types.Structs;
using System.Text.Json;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowDefinitionRulesTests
{
    [Theory]
    [InlineData("@status == 'Completed'")]
    [InlineData("@status=='Completed'&&$.price>=10")]
    [InlineData("a:@status != 'Skipped' && (a:$.item.name == 'x' || $.total < -1.5)")]
    [InlineData("$.time == '10:30'")]
    [InlineData("$.name == ''")]
    public void Condition_Valid_ShouldPass(string expression)
        => ValidateCondition(expression).Should().BeEmpty();

    [Theory]
    [InlineData("")]
    [InlineData("result.status == 'success'")]
    [InlineData("@status > 'Completed'")]
    [InlineData("@status == 'Done'")]
    [InlineData("@status ==")]
    [InlineData("$. == 1")]
    [InlineData("$.a..b == 1")]
    [InlineData("$.price = 5")]
    [InlineData("$.price")]
    [InlineData("$.name == two words")]
    [InlineData("$.name == 'a' b")]
    [InlineData("$.name == 'a' && (")]
    [InlineData("missing:@status == 'Completed'")]
    [InlineData("later:@status == 'Completed'")]
    [InlineData("gate:@status == 'Completed'")]
    public void Condition_Invalid_ShouldNameTheStep(string expression)
        => ValidateCondition(expression).Should().ContainSingle().Which.Should().StartWith("Step 'Gate', condition: ");

    [Theory]
    [InlineData(null)]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"expression\": 5}")]
    public void Condition_InvalidConfig_ShouldFail(string config)
        => WorkflowDefinitionRules.Validate(Steps(config, null), _edges).Should().ContainSingle();

    [Fact]
    public void Condition_WithoutATaskBeforeIt_ShouldFail()
        => WorkflowDefinitionRules.Validate([new() { TempId = "gate", StepName = "Gate", NodeType = WorkflowNodeType.Condition, NodeConfigJson = Config("$.x == 1") }], []).Should().ContainSingle();

    [Fact]
    public void Condition_ReferringToASavedStep_ShouldCompareIdsAsGuids()
    {
        var id = Guid.CreateVersion7();

        WorkflowDefinitionRules.Validate(
            [
                new() { TempId = id.ToString(), StepName = "A", NodeType = WorkflowNodeType.Task },
                new() { TempId = "gate", StepName = "Gate", NodeType = WorkflowNodeType.Condition, NodeConfigJson = Config($"{id.ToString().ToUpperInvariant()}:@status == 'Completed'") },
            ],
            [new() { SourceTempId = id.ToString(), TargetTempId = "gate" }]).Should().BeEmpty();
    }

    [Theory]
    [InlineData("{\"a:total\": \"amount\"}")]
    [InlineData("{\"a:*\": \"payload\", \"total\": \"order.amount\", \"a:$.item.name\": \"$.title\"}")]
    public void Mappings_Valid_ShouldPass(string mappings)
        => WorkflowDefinitionRules.Validate(Steps(Config("@status == 'Completed'"), mappings), _edges).Should().BeEmpty();

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"a:total\": 5}")]
    [InlineData("{\"a:total\": \"\"}")]
    [InlineData("{\"a:total\": null}")]
    [InlineData("{\"a:\": \"x\"}")]
    [InlineData("{\":total\": \"x\"}")]
    [InlineData("{\"a:b..c\": \"x\"}")]
    [InlineData("{\"missing:total\": \"x\"}")]
    [InlineData("{\"gate:total\": \"x\"}")]
    [InlineData("{\"later:total\": \"x\"}")]
    public void Mappings_Invalid_ShouldNameTheStep(string mappings)
        => WorkflowDefinitionRules.Validate(Steps(Config("@status == 'Completed'"), mappings), _edges)
                                  .Should().ContainSingle().Which.Should().StartWith("Step 'Later', data mappings: ");

    [Fact]
    public void Mappings_WithoutAParent_ShouldFail()
        => WorkflowDefinitionRules.Validate([new() { TempId = "a", StepName = "A", NodeType = WorkflowNodeType.Task, DataMappings = "{\"total\": \"x\"}" }], []).Should().ContainSingle();

    [Fact]
    public void Validators_ShouldRejectABadCondition()
    {
        var steps = Steps(Config("nonsense"), null);

        new CreateWorkflowCommandValidator().Validate(new CreateWorkflowCommand { Name = "W", Steps = steps, Edges = _edges })
                                            .Errors.Should().Contain(e => e.ErrorMessage.StartsWith("Step 'Gate', condition: "));

        new UpdateWorkflowCommandValidator().Validate(new UpdateWorkflowCommand
        {
            WorkflowId = Guid.CreateVersion7(),
            Steps = new UpdateProperty<List<CreateWorkflowStepDto>> { Value = steps, IsUpdated = true },
            Edges = new UpdateProperty<List<CreateWorkflowEdgeDto>> { Value = _edges, IsUpdated = true },
        }).Errors.Should().Contain(e => e.ErrorMessage.StartsWith("Step 'Gate', condition: "));
    }

    // a -> gate -> later
    private static readonly List<CreateWorkflowEdgeDto> _edges =
    [
        new() { SourceTempId = "a", TargetTempId = "gate" },
        new() { SourceTempId = "gate", TargetTempId = "later", SourcePort = "true" },
    ];

    private static List<string> ValidateCondition(string expression) => WorkflowDefinitionRules.Validate(Steps(Config(expression), null), _edges);

    private static string Config(string expression) => JsonSerializer.Serialize(new { expression });

    private static List<CreateWorkflowStepDto> Steps(string nodeConfig, string laterMappings) =>
    [
        new() { TempId = "a", StepName = "A", NodeType = WorkflowNodeType.Task, JobId = Guid.CreateVersion7() },
        new() { TempId = "gate", StepName = "Gate", NodeType = WorkflowNodeType.Condition, NodeConfigJson = nodeConfig },
        new() { TempId = "later", StepName = "Later", NodeType = WorkflowNodeType.Task, JobId = Guid.CreateVersion7(), DataMappings = laterMappings },
    ];
}
