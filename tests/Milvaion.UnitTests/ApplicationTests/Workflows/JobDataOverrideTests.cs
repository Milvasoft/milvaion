using FluentAssertions;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Features.Workflows.UpdateWorkflow;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Types.Structs;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class JobDataOverrideTests
{
    [Theory]
    [InlineData("{\"a\":1,\"b\":2}", "{\"b\":3,\"c\":null}", "{\"a\":1,\"b\":3,\"c\":null}")]
    [InlineData(null, "{\"a\":1}", "{\"a\":1}")]
    [InlineData("", "{\"a\":1}", "{\"a\":1}")]
    [InlineData("{\"p\":\"{{secret:db}}\"}", "{\"q\":\"{{secret:mail}}\"}", "{\"p\":\"{{secret:db}}\",\"q\":\"{{secret:mail}}\"}")]
    public void Merge_ShouldReplaceTopLevelProperties(string jobData, string jobDataOverride, string expected)
    {
        var merged = JobDataOverride.Merge(jobData, jobDataOverride);

        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(merged), JsonNode.Parse(expected)), merged);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("{}")]
    public void Merge_WithoutAnOverride_ShouldReturnTheJobData(string jobDataOverride)
        => JobDataOverride.Merge("not json", jobDataOverride).Should().Be("not json");

    [Theory]
    [InlineData("{}", "{private")]
    [InlineData("{}", "[\"private\"]")]
    [InlineData("{}", "\"private\"")]
    [InlineData("{}", "null")]
    [InlineData("{}", "{\"private\":1,\"private\":2}")]
    [InlineData("[\"private\"]", "{\"a\":1}")]
    [InlineData("private", "{\"a\":1}")]
    public void Merge_ThatCannotBeApplied_ShouldFailWithoutEchoingTheData(string jobData, string jobDataOverride)
    {
        var act = () => JobDataOverride.Merge(jobData, jobDataOverride);

        act.Should().Throw<FormatException>().Which.Message.Should().NotContain("private");
    }

    [Theory]
    [InlineData("{not json", false)]
    [InlineData("[1]", false)]
    [InlineData("null", false)]
    [InlineData("{\"a\":1}", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    public void TriggerValidator_ShouldRejectInvalidStepJobData(string stepJobData, bool valid)
    {
        var stepId = Guid.CreateVersion7();

        var result = new TriggerWorkflowCommandValidator().Validate(new TriggerWorkflowCommand
        {
            WorkflowId = Guid.CreateVersion7(),
            StepJobData = new() { [stepId] = stepJobData }
        });

        result.IsValid.Should().Be(valid);

        if (!valid)
            result.Errors.Should().ContainSingle().Which.ErrorMessage.Should().Contain(stepId.ToString());
    }

    [Fact]
    public void TriggerValidator_WithoutStepJobData_ShouldPass()
        => new TriggerWorkflowCommandValidator().Validate(new TriggerWorkflowCommand { WorkflowId = Guid.CreateVersion7() }).IsValid.Should().BeTrue();

    [Fact]
    public void Merge_ShouldNameTheDataThatIsNotAnObject()
    {
        var act = () => JobDataOverride.Merge("{}", "[1]", "job data of this run");

        act.Should().Throw<FormatException>().WithMessage("The job data of this run is not a JSON object.");
    }

    [Theory]
    [InlineData("{not json", false)]
    [InlineData("[1]", false)]
    [InlineData("null", false)]
    [InlineData("{\"a\":1}", true)]
    [InlineData("", true)]
    [InlineData(null, true)]
    public void Validators_ShouldRejectAnInvalidOverride(string jobDataOverride, bool valid)
    {
        List<CreateWorkflowStepDto> steps = [new() { TempId = "a", StepName = "Load", NodeType = WorkflowNodeType.Task, JobId = Guid.CreateVersion7(), JobDataOverride = jobDataOverride }];

        var create = new CreateWorkflowCommandValidator().Validate(new CreateWorkflowCommand { Name = "W", Steps = steps });
        var update = new UpdateWorkflowCommandValidator().Validate(new UpdateWorkflowCommand
        {
            WorkflowId = Guid.CreateVersion7(),
            Steps = new UpdateProperty<List<CreateWorkflowStepDto>> { Value = steps, IsUpdated = true },
            Edges = new UpdateProperty<List<CreateWorkflowEdgeDto>> { Value = [], IsUpdated = true },
        });

        create.IsValid.Should().Be(valid);
        update.IsValid.Should().Be(valid);

        if (!valid)
        {
            create.Errors.Should().ContainSingle().Which.ErrorMessage.Should().StartWith("Step 'Load', job data override: ");
            update.Errors.Should().ContainSingle().Which.ErrorMessage.Should().StartWith("Step 'Load', job data override: ");
        }
    }
}
