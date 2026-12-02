using FluentAssertions;
using Milvaion.Application.Features.Workflows;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowRunFactoryTests
{
    // a -> b -> condition -> c, and d -> e
    [Theory]
    [InlineData("b", "", "ade")]
    [InlineData("?", "", "abde")]
    [InlineData("c", "", "abde")]
    [InlineData("a", "", "de")]
    [InlineData("c", "d", "ab")]
    [InlineData("c", "a", "de")]
    public void GetKeptSteps_ShouldLeaveOutWhatDependsOnTheStepOrOnAStepThatHasToRun(string from, string failed, string expected)
    {
        var steps = "ab?cde".ToDictionary(k => k, k => new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = $"{k}", JobId = Guid.CreateVersion7(), NodeType = k == '?' ? WorkflowNodeType.Condition : WorkflowNodeType.Task });

        var definition = new WorkflowDefinition
        {
            Steps = [.. steps.Values],
            Edges = [.. new[] { "ab", "b?", "?c", "de" }.Select(e => new WorkflowEdgeDefinition { SourceStepId = steps[e[0]].Id, TargetStepId = steps[e[1]].Id })],
        };

        var occurrences = steps.Values.Where(s => s.NodeType == WorkflowNodeType.Task).ToDictionary(s => s.Id, s => new JobOccurrence { JobId = s.JobId!.Value, StepStatus = s.Key == failed ? WorkflowStepStatus.Failed : WorkflowStepStatus.Completed });

        var kept = WorkflowRunFactory.GetKeptSteps(definition, occurrences, steps[from[0]].Id);

        string.Concat(definition.Steps.Where(s => kept.Contains(s.Id)).Select(s => s.Key)).Should().Be(expected);
    }
}
