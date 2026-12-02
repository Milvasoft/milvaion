using FluentAssertions;
using Milvaion.Application.Workflows;
using Milvaion.Infrastructure.BackgroundServices;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json;

namespace Milvaion.UnitTests.InfrastructureTests;

/// <summary>
/// The engine rules that need no database: condition evaluation and which steps a failure blocks. Conditions are written
/// in version 1 and upgraded, so these also check that they keep their meaning.
/// </summary>
public class WorkflowEngineRulesTests
{
    private readonly Dictionary<Guid, WorkflowStepDefinition> _steps = [];
    private readonly List<WorkflowEdgeDefinition> _edges = [];
    private readonly Dictionary<Guid, JobOccurrence> _occurrences = [];
    private readonly Dictionary<Guid, WorkflowStepStatus> _virtual = [];

    [Theory]
    [InlineData("$.price > 50", "{\"price\":60}", true)]
    [InlineData("$.price > 50", "{\"price\":10}", false)]
    [InlineData("$.price>50", "{\"price\":60}", true)]
    [InlineData("$.price >= 1.5", "{\"price\":1.5}", true)]
    [InlineData("$.price > 50", "{}", false)]
    [InlineData("$.price > 50", null, false)]
    [InlineData("$.state == 'ok'", "{\"State\":\"OK\"}", true)]
    [InlineData("$.state == 'ok'", "{}", false)]
    [InlineData("$.state != 'ok'", "{}", true)]
    [InlineData("$.flag == true", "{\"flag\":true}", true)]
    [InlineData("$.note == 'a >= b'", "{\"note\":\"a >= b\"}", true)]
    [InlineData("@status == 'Completed'", null, true)]
    [InlineData("@status != 'Completed'", null, false)]
    public void EvaluateCondition_ShouldCompareTheParent(string expression, string result, bool expected)
    {
        var task = Task(WorkflowStepStatus.Completed, result);
        var gate = Condition(expression, task);

        Evaluate(gate).Should().Be(expected);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("$.price >")]
    [InlineData("($.price > 1")]
    [InlineData("$.price > 1")]
    [InlineData("11111111-1111-1111-1111-111111111111:@status == 'Completed'")]
    public void EvaluateCondition_ThatCannotBeEvaluated_ShouldThrow(string expression)
    {
        // The result is text where a number is needed, which fails the last valid expression too.
        var task = Task(WorkflowStepStatus.Completed, "{\"price\":\"cheap\"}");
        var gate = Condition(expression, task);

        var act = () => Evaluate(gate);

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void EvaluateCondition_ResultThatIsNotJson_ShouldThrow()
    {
        var gate = Condition("$.price == 1", Task(WorkflowStepStatus.Completed, "plain text"));
        var act = () => Evaluate(gate);

        act.Should().Throw<FormatException>();
    }

    [Fact]
    public void EvaluateCondition_AfterAMerge_ShouldCheckTheTasksBehindIt()
    {
        var merge = Node(WorkflowNodeType.Merge, Task(WorkflowStepStatus.Completed, "{\"n\":1}"), Task(WorkflowStepStatus.Completed, "{\"n\":2}"));

        Evaluate(Condition("$.n >= 1", merge)).Should().BeTrue();
        Evaluate(Condition("$.n >= 2", merge)).Should().BeFalse();
    }

    [Fact]
    public void GetUpstreamTasks_ShouldFollowEdgeOrderAndStopAtTasks()
    {
        var root = Task(WorkflowStepStatus.Completed);
        var first = Task(WorkflowStepStatus.Completed, null, root);
        var second = Task(WorkflowStepStatus.Completed, null, root);
        var target = Task(WorkflowStepStatus.Pending, null, first, second);

        WorkflowGraph.GetUpstreamTasks(target, _steps, _edges).Should().Equal(first, second);
    }

    [Fact]
    public void Failure_ShouldBlockDirectAndIndirectDependentsOnly()
    {
        var root = Task(WorkflowStepStatus.Completed);
        var failed = Task(WorkflowStepStatus.Failed, null, root);
        var direct = Task(WorkflowStepStatus.Pending, null, failed);
        var indirect = Task(WorkflowStepStatus.Pending, null, direct);
        var independent = Task(WorkflowStepStatus.Pending, null, root);
        var merge = Node(WorkflowNodeType.Merge, indirect, independent);
        var afterMerge = Task(WorkflowStepStatus.Pending, null, merge);

        Blocked().Should().BeEquivalentTo([direct, indirect, merge, afterMerge]);
    }

    [Fact]
    public void Failure_ShouldNotBlockAConditionThatChecksTheFailedStepsStatus()
    {
        var failed = Task(WorkflowStepStatus.Failed);
        var gate = Condition("@status == 'Failed'", failed);
        Task(WorkflowStepStatus.Pending, null, gate);

        Blocked().Should().BeEmpty();
        Evaluate(gate).Should().BeTrue();
    }

    [Fact]
    public void Failure_ShouldBlockAConditionThatDoesNotCheckTheFailedStepsStatus()
    {
        var other = Task(WorkflowStepStatus.Completed);
        var failed = Task(WorkflowStepStatus.Failed);
        var byResult = Condition("$.x == 1", failed);
        var byOtherStep = Condition($"{other}:@status == 'Completed'", failed, other);
        var indirect = Condition("@status == 'Skipped'", Task(WorkflowStepStatus.Skipped, null, byResult));

        Blocked().Should().Contain([byResult, byOtherStep, indirect]);
    }

    [Fact]
    public void FailedCondition_ShouldBlockItsDependents()
    {
        var gate = Condition("nonsense", Task(WorkflowStepStatus.Completed));
        var next = Task(WorkflowStepStatus.Pending, null, gate);
        _virtual[gate] = WorkflowStepStatus.Failed;

        Blocked().Should().BeEquivalentTo([next]);
    }

    private HashSet<Guid> Blocked()
    {
        Upgrade();

        return WorkflowEngineService.GetStepsBlockedByFailure(_steps, _edges, _occurrences, _virtual);
    }

    private bool Evaluate(Guid gate)
    {
        Upgrade();

        var run = new WorkflowRun { Id = Guid.CreateVersion7(), StepOccurrences = [.. _occurrences.Values] };

        return WorkflowEngineService.EvaluateCondition(_steps[gate], WorkflowEngineService.CreateExpressionContext(run, _steps), DateTimeOffset.UtcNow);
    }

    private void Upgrade() => WorkflowUpgrader.Upgrade(new WorkflowDefinition { Steps = [.. _steps.Values], Edges = _edges });

    private Guid Task(WorkflowStepStatus status, string result = null, params Guid[] parents)
    {
        var id = Node(WorkflowNodeType.Task, parents);

        _occurrences[id] = new JobOccurrence { WorkflowStepId = id, StepStatus = status, Result = result };

        return id;
    }

    private Guid Condition(string expression, params Guid[] parents)
    {
        var id = Node(WorkflowNodeType.Condition, parents);

        _steps[id].NodeConfigJson = JsonSerializer.Serialize(new { expression });

        return id;
    }

    private Guid Node(WorkflowNodeType type, params Guid[] parents)
    {
        var id = Guid.CreateVersion7();

        _steps[id] = new WorkflowStepDefinition { Id = id, NodeType = type, StepName = type.ToString() };
        _edges.AddRange(parents.Select((p, i) => new WorkflowEdgeDefinition { SourceStepId = p, TargetStepId = id, Order = i }));

        if (type != WorkflowNodeType.Task)
            _virtual[id] = WorkflowStepStatus.Pending;

        return id;
    }
}
