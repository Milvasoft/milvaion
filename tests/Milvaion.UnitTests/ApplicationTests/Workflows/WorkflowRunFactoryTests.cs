using FluentAssertions;
using Milvaion.Application.Features.Workflows;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowRunFactoryTests
{
    // a -> b -> condition -> c, and d -> e
    [Theory]
    [InlineData("b", "", "ade")]
    [InlineData("?", "", "abde")]
    [InlineData("c", "", "ab?de")]
    [InlineData("a", "", "de")]
    [InlineData("c", "d", "ab?")]
    [InlineData("c", "a", "de")]
    [InlineData("d", "?", "ab")]
    public void GetKeptSteps_ShouldLeaveOutWhatDependsOnTheStepOrOnAStepThatHasToRun(string from, string failed, string expected)
    {
        var (definition, steps) = Define("ab?cde", "ab", "b?", "?c", "de");

        var kept = WorkflowRunFactory.GetKeptSteps(definition, Occurrences(steps, failed), steps[from[0]].Id, Nodes(steps, failed));

        Keys(definition, kept).Should().Be(expected);
    }

    [Fact]
    public void GetKeptSteps_WithoutStepRunsOfTheNodes_ShouldRunTheNodesAndWhatFollowsThemAgain()
    {
        var (definition, steps) = Define("ab?cde", "ab", "b?", "?c", "de");

        var kept = WorkflowRunFactory.GetKeptSteps(definition, Occurrences(steps, ""), steps['d'].Id);

        Keys(definition, kept).Should().Be("ab");
    }

    // Root b; a -> c (a condition that failed) -> y, which was skipped because of it.
    [Fact]
    public void GetKeptSteps_ShouldNotKeepAStepSkippedBecauseANodeBeforeItFailed()
    {
        var (definition, steps) = Define("bacy", "ac", "cy");
        steps['c'].NodeType = WorkflowNodeType.Condition;

        var occurrences = Occurrences(steps, "");
        occurrences[steps['y'].Id].StepStatus = WorkflowStepStatus.Skipped;

        var nodes = Nodes(steps, "c");

        var kept = WorkflowRunFactory.GetKeptSteps(definition, occurrences, steps['b'].Id, nodes);

        Keys(definition, kept).Should().Be("a");
    }

    [Fact]
    public void GetKeptSteps_ShouldKeepASkippedNodeAndWhatFollowsIt()
    {
        var (definition, steps) = Define("a?mc", "a?", "?m", "mc");
        steps['m'].NodeType = WorkflowNodeType.Merge;

        var nodes = Nodes(steps, "");
        nodes[steps['?'].Id].Status = WorkflowStepStatus.Skipped;

        var kept = WorkflowRunFactory.GetKeptSteps(definition, Occurrences(steps, ""), steps['c'].Id, nodes);

        Keys(definition, kept).Should().Be("a?m");
    }

    [Theory]
    [InlineData(WorkflowNodeType.Approval)]
    [InlineData(WorkflowNodeType.WaitForEvent)]
    [InlineData(WorkflowNodeType.SubWorkflow)]
    [InlineData(WorkflowNodeType.ForEach)]
    [InlineData(WorkflowNodeType.Transform)]
    [InlineData(WorkflowNodeType.KvStore)]
    [InlineData(WorkflowNodeType.FileData)]
    [InlineData(WorkflowNodeType.Delay)]
    public void GetKeptSteps_ShouldKeepACompletedNodeBeforeTheStep(WorkflowNodeType type)
    {
        // a -> n -> b
        var (definition, steps) = Define("anb", "an", "nb");
        steps['n'].NodeType = type;

        var kept = WorkflowRunFactory.GetKeptSteps(definition, Occurrences(steps, ""), steps['b'].Id, Nodes(steps, ""));

        Keys(definition, kept).Should().Be("an");
    }

    [Theory]
    [InlineData(WorkflowStepStatus.Failed)]
    [InlineData(WorkflowStepStatus.Running)]
    [InlineData(WorkflowStepStatus.Cancelled)]
    [InlineData(WorkflowStepStatus.Pending)]
    public void GetKeptSteps_ShouldRunANodeThatDidNotCompleteAgain(WorkflowStepStatus status)
    {
        var (definition, steps) = Define("anb", "an", "nb");
        steps['n'].NodeType = WorkflowNodeType.Approval;

        var nodes = Nodes(steps, "");
        nodes[steps['n'].Id].Status = status;

        var kept = WorkflowRunFactory.GetKeptSteps(definition, Occurrences(steps, ""), steps['a'].Id, nodes);

        kept.Should().BeEmpty();

        WorkflowRunFactory.GetKeptSteps(definition, Occurrences(steps, ""), steps['b'].Id, nodes).Should().BeEquivalentTo([steps['a'].Id]);
    }

    [Fact]
    public void GetKeptSteps_ShouldRunANodeAgainWhoseTypeOrConfigurationChanged()
    {
        var (definition, steps) = Define("anb", "an", "nb");
        steps['n'].NodeType = WorkflowNodeType.Transform;
        steps['n'].Config = new JsonObject { ["expression"] = "1" };

        var nodes = Nodes(steps, "");

        var previous = new WorkflowDefinition
        {
            Steps = [.. definition.Steps.Select(s => new WorkflowStepDefinition { Id = s.Id, Key = s.Key, JobId = s.JobId, NodeType = s.NodeType, Config = s.Config?.DeepClone().AsObject() })],
            Edges = definition.Edges,
        };

        WorkflowRunFactory.GetKeptSteps(definition, Occurrences(steps, ""), steps['b'].Id, nodes, previous).Should().HaveCount(2);

        previous.Steps.Single(s => s.Id == steps['n'].Id).Config = new JsonObject { ["expression"] = "2" };

        Keys(definition, WorkflowRunFactory.GetKeptSteps(definition, Occurrences(steps, ""), steps['b'].Id, nodes, previous)).Should().Be("a");

        nodes[steps['n'].Id].NodeType = WorkflowNodeType.Condition;

        Keys(definition, WorkflowRunFactory.GetKeptSteps(definition, Occurrences(steps, ""), steps['b'].Id, nodes)).Should().Be("a");
    }

    [Fact]
    public void GetKeptSteps_ShouldRunAStepAgainThatWasTurnedOnOrOff()
    {
        var (definition, steps) = Define("ab", "ab");

        var occurrences = Occurrences(steps, "");
        occurrences[steps['a'].Id].StepStatus = WorkflowStepStatus.Skipped;

        var previous = new WorkflowDefinition
        {
            Steps = [.. definition.Steps.Select(s => new WorkflowStepDefinition { Id = s.Id, Key = s.Key, JobId = s.JobId, Disabled = s.Key == "a" })],
            Edges = definition.Edges,
        };

        WorkflowRunFactory.GetKeptSteps(definition, occurrences, steps['b'].Id, null, previous).Should().BeEmpty();
    }

    [Fact]
    public void CopyNode_ShouldCopyWhatTheNodeRecordedIntoTheRerun()
    {
        var run = new WorkflowRun { Id = Guid.CreateVersion7(), ProjectId = 7, CreatedAt = DateTime.UtcNow };
        var stepId = Guid.CreateVersion7();
        var ended = DateTime.UtcNow.AddMinutes(-5);

        var rows = new[]
        {
            new WorkflowStepRun { Id = Guid.CreateVersion7(), RunId = Guid.CreateVersion7(), StepId = stepId, StepKey = "each", NodeType = WorkflowNodeType.ForEach, Iteration = 0, Status = WorkflowStepStatus.Completed, Port = "done", Output = "[1,2]", Input = "{}", EndedAt = ended, WakeAt = ended, ClaimedBy = "x", PublishedAt = ended },
            new WorkflowStepRun { Id = Guid.CreateVersion7(), StepId = stepId, StepKey = "each", NodeType = WorkflowNodeType.ForEach, Iteration = 1, Status = WorkflowStepStatus.Completed, Output = "1", ChildRunId = Guid.CreateVersion7() },
        };

        var copies = WorkflowRunFactory.CopyNode(run, rows);

        copies.Should().HaveCount(2);
        copies.Should().AllSatisfy(c =>
        {
            c.RunId.Should().Be(run.Id);
            c.ProjectId.Should().Be(7);
            c.WakeAt.Should().BeNull();
            c.ClaimedBy.Should().BeNull();
            c.PublishedAt.Should().BeNull();
            c.Id.Should().NotBe(rows[0].Id).And.NotBe(rows[1].Id);
        });
        copies[0].Should().BeEquivalentTo(new { StepId = stepId, Iteration = 0, Status = WorkflowStepStatus.Completed, Port = "done", Output = "[1,2]", Input = "{}", EndedAt = ended });
        copies[1].Should().BeEquivalentTo(new { Iteration = 1, Output = "1", rows[1].ChildRunId });
    }

    private static (WorkflowDefinition Definition, Dictionary<char, WorkflowStepDefinition> Steps) Define(string keys, params string[] edges)
    {
        var steps = keys.ToDictionary(k => k, k => new WorkflowStepDefinition { Id = Guid.CreateVersion7(), Key = $"{k}", JobId = Guid.CreateVersion7(), NodeType = k == '?' ? WorkflowNodeType.Condition : WorkflowNodeType.Task });

        var definition = new WorkflowDefinition
        {
            Steps = [.. steps.Values],
            Edges = [.. edges.Select(e => new WorkflowEdgeDefinition { SourceStepId = steps[e[0]].Id, TargetStepId = steps[e[1]].Id })],
        };

        return (definition, steps);
    }

    private static Dictionary<Guid, JobOccurrence> Occurrences(Dictionary<char, WorkflowStepDefinition> steps, string failed)
        => steps.Values.Where(s => s.NodeType == WorkflowNodeType.Task)
                       .ToDictionary(s => s.Id, s => new JobOccurrence { JobId = s.JobId!.Value, StepStatus = s.Key == failed ? WorkflowStepStatus.Failed : WorkflowStepStatus.Completed });

    private static Dictionary<Guid, WorkflowStepRun> Nodes(Dictionary<char, WorkflowStepDefinition> steps, string failed)
        => steps.Values.Where(s => s.NodeType != WorkflowNodeType.Task)
                       .ToDictionary(s => s.Id, s => new WorkflowStepRun { StepId = s.Id, NodeType = s.NodeType, Status = s.Key == failed ? WorkflowStepStatus.Failed : WorkflowStepStatus.Completed });

    private static string Keys(WorkflowDefinition definition, HashSet<Guid> kept) => string.Concat(definition.Steps.Where(s => kept.Contains(s.Id)).Select(s => s.Key));
}
