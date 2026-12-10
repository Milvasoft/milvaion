using FluentAssertions;
using Milvaion.Application.Features.Workflows;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowStepErrorTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("plain", "plain")]
    [InlineData("two\nlines", "two\nlines")]
    [InlineData("Type: System.Exception\nMessage: no money\nStackTrace:    at A.B()\n", "no money")]
    [InlineData("Type: E\nMessage: first\nsecond\r\nStackTrace: \n\nInner Exception:\nType: F\nMessage: inner\nStackTrace: \n", "first\nsecond")]
    [InlineData("[PERMANENT FAILURE] Type: E\nMessage: bad\nStackTrace: x\n", "bad")]
    [InlineData("Max retries (0) exceeded. Original exception: Type: E\nMessage: bad\nStackTrace: x\n", "bad")]
    [InlineData("[PERMANENT FAILURE] No IJob implementation registered for type: X", "No IJob implementation registered for type: X")]
    public void GetMessage_ShouldGiveTheErrorOfTheJob(string exception, string expected) => WorkflowStepError.GetMessage(exception).Should().Be(expected);

    [Fact]
    public void RunNodes_ShouldTellWhereNodesWithoutAJobStand()
    {
        var task = new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "a", NodeType = WorkflowNodeType.Task };
        var condition = new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "c", StepName = "C", NodeType = WorkflowNodeType.Condition, Config = new JsonObject { ["expression"] = "{{ steps.a.error == 'no money' }}" } };
        var delay = new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "d", NodeType = WorkflowNodeType.Delay, Config = new JsonObject { ["seconds"] = 600 } };
        var merge = new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = "m", NodeType = WorkflowNodeType.Merge };

        var definition = new WorkflowDefinition
        {
            Steps = [task, condition, delay, merge],
            Edges =
            [
                new WorkflowEdgeDefinition { SourceStepId = task.Id, TargetStepId = condition.Id },
                new WorkflowEdgeDefinition { SourceStepId = condition.Id, TargetStepId = delay.Id, SourcePort = "true" },
                new WorkflowEdgeDefinition { SourceStepId = condition.Id, TargetStepId = merge.Id, SourcePort = "false" },
            ],
        };

        var now = DateTime.UtcNow;
        var run = new WorkflowRun { Id = Guid.CreateVersion7(), Status = WorkflowStatus.Running };
        var occurrence = new JobOccurrence { WorkflowStepId = task.Id, StepStatus = WorkflowStepStatus.Failed, EndTime = now, Exception = "Max retries (0) exceeded. Original exception: Type: E\nMessage: no money\nStackTrace: x\n" };

        WorkflowRunNodes.Get(run, definition, [occurrence]).Should().BeEmpty("the run has not started");

        run.StartTime = now.AddMinutes(-1);

        var nodes = WorkflowRunNodes.Get(run, definition, [occurrence]);
        nodes[condition.Id].Should().Match<WorkflowNodeOutcome>(n => n.Status == WorkflowStepStatus.Completed && n.Port == "true");
        // Reached and waiting, so told apart from a node the run has not reached.
        nodes[delay.Id].Status.Should().Be(WorkflowStepStatus.Delayed);
        nodes[merge.Id].Status.Should().Be(WorkflowStepStatus.Skipped);

        run.Status = WorkflowStatus.Cancelled;
        run.EndTime = now;
        WorkflowRunNodes.Get(run, definition, [occurrence])[delay.Id].Status.Should().Be(WorkflowStepStatus.Cancelled);
    }
}
