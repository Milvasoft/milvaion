using FluentAssertions;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowRunPlannerTests
{
    private static readonly DateTime _start = new(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc);

    private readonly Dictionary<Guid, WorkflowStepDefinition> _steps = [];
    private readonly List<WorkflowEdgeDefinition> _edges = [];
    private readonly Dictionary<Guid, WorkflowTaskState> _tasks = [];
    private DateTime _now = _start.AddMinutes(10);

    #region Version 1 conditions, through the upgrade

    [Theory]
    [InlineData("$.price > 50", "{\"price\":60}", true)]
    [InlineData("$.price > 50", "{\"price\":10}", false)]
    [InlineData("$.price>50", "{\"price\":60}", true)]
    [InlineData("$.price > 50", "{\"price\":\"60\"}", true)]
    [InlineData("$.price >= 1.5", "{\"price\":1.5}", true)]
    [InlineData("$.price > 50", "{}", false)]
    [InlineData("$.price > 50", null, false)]
    [InlineData("$.state == 'ok'", "{\"State\":\"OK\"}", true)]
    [InlineData("$.state == 'ok'", "{}", false)]
    [InlineData("$.state != 'ok'", "{}", true)]
    [InlineData("$.state != 'ok'", "{\"state\":\"ok\"}", false)]
    [InlineData("$.flag == true", "{\"flag\":true}", true)]
    [InlineData("$.count == 5", "{\"count\":5}", true)]
    [InlineData("$.item.name == 'it'", "{\"item\":{\"name\":\"it\"}}", true)]
    [InlineData("$.note == 'a >= b'", "{\"note\":\"a >= b\"}", true)]
    [InlineData("@status == 'Completed'", null, true)]
    [InlineData("@status == 'completed'", null, true)]
    [InlineData("@status != 'Completed'", null, false)]
    [InlineData("(@status == 'Failed' || $.x == 1) && $.y == 2", "{\"x\":1,\"y\":2}", true)]
    public void UpgradedCondition_ShouldKeepItsMeaning(string expression, string result, bool expected)
    {
        var gate = OldCondition(expression, Task(WorkflowStepStatus.Completed, result));

        Plan().Nodes[gate].Port.Should().Be(expected ? "true" : "false");
    }

    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("$.price >")]
    [InlineData("($.price > 1")]
    [InlineData("$.price > 1")]
    [InlineData("11111111-1111-1111-1111-111111111111:@status == 'Completed'")]
    public void UpgradedCondition_ThatCannotBeEvaluated_ShouldFail(string expression)
    {
        // The result is text where a number is needed, which fails the last valid expression too.
        var gate = OldCondition(expression, Task(WorkflowStepStatus.Completed, "{\"price\":\"cheap\"}"));

        Plan().Nodes[gate].Status.Should().Be(WorkflowStepStatus.Failed);
    }

    [Fact]
    public void UpgradedCondition_AfterAMerge_ShouldCheckTheTasksBehindIt()
    {
        var merge = Node(WorkflowNodeType.Merge, null, Task(WorkflowStepStatus.Completed, "{\"n\":1}"), Task(WorkflowStepStatus.Completed, "{\"n\":2}"));
        var all = OldCondition("$.n >= 1", merge);
        var notAll = OldCondition("$.n >= 2", merge);

        var plan = Plan();

        plan.Nodes[all].Port.Should().Be("true");
        plan.Nodes[notAll].Port.Should().Be("false");
    }

    #endregion

    #region Steps that are turned off

    [Fact]
    public void DisabledTask_ShouldBeSkipped_AndTheRunShouldGoOnPastIt()
    {
        var first = Task(WorkflowStepStatus.Completed);
        var off = Pending((first, null));
        _steps[off].Disabled = true;
        var next = Pending((off, "success"));
        var onError = Pending((off, "error"));

        var plan = Plan();

        // Skipped and passed in the same pass, so the next step does not wait a tick.
        plan.Skipped[off].Should().Be(WorkflowRunPlanner.DisabledReason);
        plan.Ready.Should().Equal(next);
        plan.Skipped.Keys.Should().BeEquivalentTo([off, onError]);

        Finish(off, WorkflowStepStatus.Skipped);
        plan = Plan();

        plan.Ready.Should().Equal(next);
        plan.Skipped.Keys.Should().Equal(onError);
        plan.SkippedByFailure.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{{ steps.task_2.status == 'Skipped' }}", "true")]
    [InlineData("{{ steps.task_2.status == 'Pending' }}", "false")]
    public void Condition_AfterADisabledTask_ShouldReadItAsSkipped(string expression, string port)
    {
        var first = Task(WorkflowStepStatus.Completed);
        var off = Pending((first, null));
        _steps[off].Disabled = true;
        var gate = Condition(expression, off);

        // In the pass that skips it, before the engine records the step as Skipped.
        Plan().Nodes[gate].Port.Should().Be(port);
    }

    [Fact]
    public void Condition_ShouldStillReadAPendingTaskAsPending()
    {
        var first = Task(WorkflowStepStatus.Completed);
        Pending((first, null));
        var gate = Condition("{{ steps.task_2.status == 'Pending' }}", first);

        Plan().Nodes[gate].Port.Should().Be("true");
    }

    [Fact]
    public void DisabledTask_OnABranchNotTaken_ShouldNotOpenItsPath()
    {
        var gate = Condition("{{ true }}", Task(WorkflowStepStatus.Completed));
        var off = Pending((gate, "false"));
        _steps[off].Disabled = true;
        var after = Pending((off, null));

        var plan = Plan();

        plan.Skipped[off].Should().NotBe(WorkflowRunPlanner.DisabledReason);
        plan.Skipped.Keys.Should().Contain(after);
        plan.Ready.Should().BeEmpty();
    }

    [Fact]
    public void DisabledNode_ShouldPassThrough_WithoutWaiting()
    {
        var first = Task(WorkflowStepStatus.Completed);
        var approval = Node(WorkflowNodeType.Approval, null, first);
        _steps[approval].Disabled = true;
        var approved = Pending((approval, "approved"));
        var rejected = Pending((approval, "rejected"));

        var plan = Plan();

        plan.Nodes[approval].Status.Should().Be(WorkflowStepStatus.Skipped);
        plan.Waiting.Should().BeEmpty();
        plan.Ready.Should().Equal(approved);
        plan.Skipped.Keys.Should().Equal(rejected);
    }

    [Fact]
    public void DisabledCondition_ShouldStillChooseAPath()
    {
        var gate = Condition("{{ true }}", Task(WorkflowStepStatus.Completed));
        _steps[gate].Disabled = true;

        Plan().Nodes[gate].Port.Should().Be("true");
    }

    #endregion

    #region Conditions and branches

    [Theory]
    [InlineData("{{ steps.task.result.x == 1 }}", "true")]
    [InlineData("{{ steps.task.result.missing }}", "false")]
    [InlineData("{{ steps.task.result }}", null)]
    [InlineData("{{ 1 / 0 }}", null)]
    [InlineData("true", null)]
    public void Condition_ShouldTakeAPortOrFail(string expression, string port)
    {
        var gate = Condition(expression, Task(WorkflowStepStatus.Completed, "{\"x\":1}"));

        var outcome = Plan().Nodes[gate];

        outcome.Port.Should().Be(port);
        outcome.Status.Should().Be(port == null ? WorkflowStepStatus.Failed : WorkflowStepStatus.Completed);
    }

    [Theory]
    [InlineData("{\"go\":true}", "true")]
    [InlineData("{}", "false")]
    [InlineData(null, "false")]
    public void Condition_ShouldReadTheInputOfTheRun(string input, string port)
    {
        var gate = Condition("{{ input.go }}");

        WorkflowRunPlanner.Plan(Guid.CreateVersion7(), _start, _steps, _edges, _tasks, _now, input).Nodes[gate].Port.Should().Be(port);
    }

    [Fact]
    public void Branch_NotTaken_ShouldBeSkippedToItsEnd()
    {
        var gate = Condition("{{ true }}", Task(WorkflowStepStatus.Completed));
        var taken = Pending((gate, "true"));
        var notTaken = Pending((gate, "false"));
        var afterNotTaken = Pending((notTaken, null));
        var nested = Condition("{{ true }}", afterNotTaken);
        var afterNested = Pending((nested, "true"));
        var merge = Node(WorkflowNodeType.Merge, null, taken, afterNested);
        var afterMerge = Pending((merge, null));

        var plan = Plan();

        plan.Ready.Should().Equal(taken);
        plan.Skipped.Keys.Should().BeEquivalentTo([notTaken, afterNotTaken, afterNested]);
        plan.Nodes[nested].Status.Should().Be(WorkflowStepStatus.Skipped);
        plan.Nodes[merge].Status.Should().Be(WorkflowStepStatus.Pending);

        Finish(taken, WorkflowStepStatus.Completed);
        Finish(notTaken, WorkflowStepStatus.Skipped);
        Finish(afterNotTaken, WorkflowStepStatus.Skipped);
        Finish(afterNested, WorkflowStepStatus.Skipped);

        Plan().Ready.Should().Equal(afterMerge);
    }

    [Theory]
    [InlineData(1, "low")]
    [InlineData(50, "mid")]
    [InlineData(500, "default")]
    public void Switch_ShouldTakeTheFirstCaseThatIsTrue(int x, string port)
    {
        var task = Task(WorkflowStepStatus.Completed, $"{{\"x\":{x}}}");
        var node = Node(WorkflowNodeType.Switch, """
            {"cases":[{"port":"low","expression":"{{ steps.task.result.x < 10 }}"},{"port":"mid","expression":"{{ steps.task.result.x < 100 }}"}]}
            """, task);
        var low = Pending((node, "low"));
        var mid = Pending((node, "mid"));
        var other = Pending((node, "default"));

        var plan = Plan();

        plan.Nodes[node].Port.Should().Be(port);
        plan.Ready.Should().Equal(port switch { "low" => low, "mid" => mid, _ => other });
        plan.Skipped.Should().HaveCount(2);
    }

    #endregion

    #region Merge

    [Theory]
    [InlineData(null, false)]
    [InlineData("{\"mode\":\"all\"}", false)]
    [InlineData("{\"mode\":\"any\"}", true)]
    [InlineData("{\"mode\":\"count\",\"count\":2}", true)]
    [InlineData("{\"mode\":\"count\",\"count\":3}", false)]
    public void Merge_ShouldWaitForAsManyBranchesAsItsModeSays(string config, bool completed)
    {
        var merge = Node(WorkflowNodeType.Merge, config, Task(WorkflowStepStatus.Completed), Task(WorkflowStepStatus.Completed), Task(WorkflowStepStatus.Running));

        Plan().Nodes[merge].Status.Should().Be(completed ? WorkflowStepStatus.Completed : WorkflowStepStatus.Pending);
    }

    [Theory]
    [InlineData("{\"mode\":\"any\"}", true)]
    [InlineData("{\"mode\":\"count\",\"count\":2}", false)]
    [InlineData(null, false)]
    public void Merge_WithAFailedBranch_ShouldOnlyGoOnIfItDoesNotNeedIt(string config, bool completed)
    {
        var merge = Node(WorkflowNodeType.Merge, config, Task(WorkflowStepStatus.Completed), Task(WorkflowStepStatus.Failed));

        var outcome = Plan().Nodes[merge];

        outcome.Status.Should().Be(completed ? WorkflowStepStatus.Completed : WorkflowStepStatus.Skipped);
        outcome.Blocked.Should().Be(!completed);
    }

    [Fact]
    public void Merge_WithoutAnActiveBranch_ShouldBeSkipped()
    {
        var gate = Condition("{{ false }}", Task(WorkflowStepStatus.Completed));
        var merge = Node(WorkflowNodeType.Merge, "{\"mode\":\"any\"}", Pending((gate, "true")));

        Plan().Nodes[merge].Status.Should().Be(WorkflowStepStatus.Skipped);
    }

    #endregion

    #region WaitForEvent

    [Fact]
    public void WaitForEvent_ShouldWaitUntilItsTimeout_AndTakeTheTimeoutPortThen()
    {
        var task = Task(WorkflowStepStatus.Completed);
        var wait = Node(WorkflowNodeType.WaitForEvent, "{\"eventName\":\"paid\",\"timeoutSeconds\":60}", task);
        var received = Pending((wait, "received"));
        var timedOut = Pending((wait, "timeout"));
        _tasks[task] = _tasks[task] with { EndTime = _now.AddSeconds(-30) };

        var plan = Plan();

        plan.Nodes[wait].Should().Match<WorkflowNodeOutcome>(n => n.Status == WorkflowStepStatus.Running && !n.IsFinal && n.At == _now.AddSeconds(-30));
        plan.Waiting.Should().ContainKey(wait);
        plan.WaitingUntil.Should().Be(_now.AddSeconds(30));
        plan.Ready.Should().BeEmpty();

        _now = _now.AddSeconds(30);

        plan = Plan();
        plan.Nodes[wait].Port.Should().Be("timeout");
        plan.Ready.Should().Equal(timedOut);
        plan.Skipped.Should().ContainKey(received);
    }

    [Fact]
    public void WaitForEvent_ThatGotItsEvent_ShouldGiveThePayloadToExpressions()
    {
        var wait = Node(WorkflowNodeType.WaitForEvent, "{\"eventName\":\"paid\"}");
        var gate = Condition("{{ steps.waitforevent.result.amount > 10 }}", wait);
        var big = Pending((gate, "true"));

        Plan().Nodes[wait].Status.Should().Be(WorkflowStepStatus.Running);

        var recorded = new Dictionary<Guid, WorkflowNodeOutcome> { [wait] = new(WorkflowStepStatus.Completed, "received", _now, Result: "{\"amount\":12}") };

        WorkflowUpgrader.Upgrade(new WorkflowDefinition { Steps = [.. _steps.Values], Edges = [] });

        var plan = WorkflowRunPlanner.Plan(Guid.CreateVersion7(), _start, _steps, _edges, _tasks, _now, recorded: recorded);

        plan.Nodes[gate].Port.Should().Be("true");
        plan.Ready.Should().Equal(big);
        plan.Waiting.Should().BeEmpty();
    }

    #endregion

    #region SubWorkflow

    [Fact]
    public void SubWorkflow_ShouldWaitWithoutATimeout_AndGiveTheResultsOfTheRun()
    {
        var sub = Node(WorkflowNodeType.SubWorkflow, "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\",\"timeoutSeconds\":1}");
        var gate = Condition("{{ steps.subworkflow.result.leaf.total > 10 }}", sub);
        var big = Pending((gate, "true"));

        _now = _now.AddHours(1);

        var plan = Plan();
        plan.Nodes[sub].Status.Should().Be(WorkflowStepStatus.Running);
        plan.Waiting.Should().ContainKey(sub);
        plan.WaitingUntil.Should().BeNull("a run that a step starts has the timeout of its own workflow");

        var recorded = new Dictionary<Guid, WorkflowNodeOutcome> { [sub] = new(WorkflowStepStatus.Completed, "success", _now, Result: "{\"leaf\":{\"total\":12}}") };

        plan = WorkflowRunPlanner.Plan(Guid.CreateVersion7(), _start, _steps, _edges, _tasks, _now, recorded: recorded);

        plan.Nodes[gate].Port.Should().Be("true");
        plan.Ready.Should().Equal(big);
    }

    [Fact]
    public void SubWorkflow_ThatFailed_ShouldTakeItsErrorEdge_AsAHandledFailure()
    {
        var sub = Node(WorkflowNodeType.SubWorkflow, "{\"workflowId\":\"0193a0b0-0000-7000-8000-000000000001\"}");
        var onSuccess = Pending((sub, "success"));
        var onError = Pending((sub, "error"));

        var recorded = new Dictionary<Guid, WorkflowNodeOutcome> { [sub] = new(WorkflowStepStatus.Failed, "error", _now, Error: "The run failed.") };

        var plan = WorkflowRunPlanner.Plan(Guid.CreateVersion7(), _start, _steps, _edges, _tasks, _now, recorded: recorded);

        plan.Ready.Should().Equal(onError);
        plan.Skipped.Should().ContainKey(onSuccess);
        plan.HandledFailures.Should().Contain(sub);
    }

    #endregion

    #region Delay

    [Fact]
    public void Delay_ShouldWaitFromTheEndOfTheStepBefore()
    {
        var task = Task(WorkflowStepStatus.Completed);
        var delay = Node(WorkflowNodeType.Delay, "{\"seconds\":60}", task);
        var next = Pending((delay, null));
        _tasks[task] = _tasks[task] with { EndTime = _now.AddSeconds(-59) };

        var plan = Plan();

        plan.WaitingUntil.Should().Be(_now.AddSeconds(1));
        plan.Ready.Should().BeEmpty();

        _now = _now.AddSeconds(1);

        Plan().Ready.Should().Equal(next);
        Plan().WaitingUntil.Should().BeNull();
    }

    [Fact]
    public void Delay_AfterADelay_ShouldAddUp()
    {
        var first = Node(WorkflowNodeType.Delay, "{\"seconds\":60}");
        Node(WorkflowNodeType.Delay, "{\"seconds\":\"{{ 60 * 60 }}\"}", first);

        Plan().WaitingUntil.Should().Be(_start.AddSeconds(3660));
    }

    [Theory]
    [InlineData("{\"until\":\"2026-12-02T12:00:00Z\"}", "2026-12-02T12:00:00Z")]
    [InlineData("{\"until\":\"{{ steps.task.result.at }}\"}", "2026-12-03T00:00:00Z")]
    [InlineData("{\"until\":\"{{ addSeconds(now(), 7200) }}\"}", "2026-12-02T11:00:00Z")]
    public void Delay_Until_ShouldWaitForTheDate(string config, string due)
    {
        Node(WorkflowNodeType.Delay, config, Task(WorkflowStepStatus.Completed, "{\"at\":\"2026-12-03\"}"));

        Plan().WaitingUntil.Should().Be(DateTimeOffset.Parse(due).UtcDateTime);
    }

    [Fact]
    public void Delay_UntilADateInThePast_ShouldNotMoveTheRunBackInTime()
    {
        _now = _start.AddSeconds(30);
        var past = Node(WorkflowNodeType.Delay, "{\"until\":\"2020-01-01T00:00:00Z\"}", Task(WorkflowStepStatus.Completed));
        var wait = Node(WorkflowNodeType.Delay, "{\"seconds\":60}", past);
        var gate = Condition("{{ now() > '2026-01-01T00:00:00Z' }}", past);

        var plan = Plan();

        plan.Nodes[past].Status.Should().Be(WorkflowStepStatus.Completed);
        plan.Nodes[past].At.Should().Be(_start);
        plan.Nodes[wait].Status.Should().Be(WorkflowStepStatus.Delayed);
        plan.WaitingUntil.Should().Be(_start.AddSeconds(60));
        plan.Nodes[gate].Port.Should().Be("true");
    }

    [Fact]
    public void Delay_UntilADateInThePast_ShouldLetNowAfterItBeTheTimeItWasReached()
    {
        _now = _start.AddSeconds(30);
        var past = Node(WorkflowNodeType.Delay, "{\"until\":\"2020-01-01T00:00:00Z\"}");
        Node(WorkflowNodeType.Delay, "{\"until\":\"{{ addSeconds(now(), 60) }}\"}", past);

        Plan().WaitingUntil.Should().Be(_start.AddSeconds(60));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{\"seconds\":-1}")]
    [InlineData("{\"seconds\":\"{{ null }}\"}")]
    [InlineData("{\"seconds\":1e300}")]
    [InlineData("{\"until\":\"{{ 'soon' }}\"}")]
    public void Delay_ThatCannotBeRead_ShouldFail(string config)
    {
        var delay = Node(WorkflowNodeType.Delay, config, Task(WorkflowStepStatus.Completed));

        Plan().Nodes[delay].Status.Should().Be(WorkflowStepStatus.Failed);
    }

    #endregion

    [Theory]
    [InlineData(WorkflowNodeType.Delay, "{\"until\":\"{{ steps.task.result.note }}\"}")]
    [InlineData(WorkflowNodeType.Delay, "{\"seconds\":\"{{ steps.task.result.note }}\"}")]
    [InlineData(WorkflowNodeType.Condition, "{\"expression\":\"{{ steps.task.result.note }}\"}")]
    [InlineData(WorkflowNodeType.Condition, "{\"expression\":\"{{ '{' + '{secret:' + steps.task.result.name + '}' + '}' }}\"}")]
    [InlineData(WorkflowNodeType.Switch, "{\"cases\":[{\"port\":\"a\",\"expression\":\"{{ steps.task.result }}\"}]}")]
    public void Config_WithASecretReferenceFromData_ShouldFailTheNodeWithoutEchoingIt(WorkflowNodeType type, string config)
    {
        var node = Node(type, config, Task(WorkflowStepStatus.Completed, "{\"note\":\"{{secret:stolen}}\",\"name\":\"stolen\"}"));

        var outcome = Plan().Nodes[node];

        outcome.Status.Should().Be(WorkflowStepStatus.Failed);
        outcome.Error.Should().Contain("secret reference").And.NotContain("stolen");
    }

    #region Failures

    [Fact]
    public void ErrorPort_ShouldHandleTheFailure()
    {
        var failed = Task(WorkflowStepStatus.Failed);
        var onSuccess = Pending((failed, null));
        var onSuccessPort = Pending((failed, "success"));
        var onError = Pending((failed, "error"));
        var afterSuccess = Pending((onSuccess, null));

        var plan = Plan();

        plan.HandledFailures.Should().Equal(failed);
        plan.Ready.Should().Equal(onError);
        plan.Skipped.Keys.Should().BeEquivalentTo([onSuccess, onSuccessPort, afterSuccess]);
        plan.Skipped[onSuccess].Should().Contain("branch");
    }

    [Fact]
    public void ErrorPort_OfACompletedStep_ShouldNotBeTaken()
    {
        var task = Task(WorkflowStepStatus.Completed);
        var onSuccess = Pending((task, "success"));
        var onError = Pending((task, "error"));

        var plan = Plan();

        plan.HandledFailures.Should().BeEmpty();
        plan.Ready.Should().Equal(onSuccess);
        plan.Skipped.Keys.Should().Equal(onError);
    }

    [Fact]
    public void ErrorPort_WhileTheStepWaitsForARetry_ShouldWait()
    {
        var waiting = Task(WorkflowStepStatus.Delayed);
        Pending((waiting, "error"));
        Pending((waiting, "success"));

        var plan = Plan();

        plan.Ready.Should().BeEmpty();
        plan.Skipped.Should().BeEmpty();
    }

    [Fact]
    public void Failure_ShouldBlockDirectAndIndirectDependentsOnly()
    {
        var root = Task(WorkflowStepStatus.Completed);
        var failed = Task(WorkflowStepStatus.Failed, null, root);
        var direct = Pending((failed, null));
        var indirect = Pending((direct, null));
        var independent = Pending((root, null));
        var merge = Node(WorkflowNodeType.Merge, null, indirect, independent);
        var afterMerge = Pending((merge, null));

        var plan = Plan();

        plan.HandledFailures.Should().BeEmpty();
        plan.Ready.Should().Equal(independent);
        plan.Skipped.Keys.Should().BeEquivalentTo([direct, indirect, afterMerge]);

        // The same once the skipped steps are stored.
        Finish(direct, WorkflowStepStatus.Skipped);
        Finish(indirect, WorkflowStepStatus.Skipped);
        Finish(afterMerge, WorkflowStepStatus.Skipped);

        Plan().Nodes[merge].Blocked.Should().BeTrue();
    }

    [Theory]
    [InlineData("{{ steps.task.status == 'Failed' }}", true)]
    [InlineData("{{ steps.task.error != null }}", true)]
    [InlineData("{{ steps.task.result == null }}", false)]
    [InlineData("{{ true }}", false)]
    public void Failure_ShouldOnlyReachAConditionThatReadsItsStatusOrError(string expression, bool reached)
    {
        var failed = Task(WorkflowStepStatus.Failed, null);
        _tasks[failed] = _tasks[failed] with { Error = "boom" };
        var gate = Condition(expression, failed);
        var next = Pending((gate, "true"));

        var plan = Plan();

        plan.Nodes[gate].Status.Should().Be(reached ? WorkflowStepStatus.Completed : WorkflowStepStatus.Skipped);
        plan.Ready.Contains(next).Should().Be(reached);
    }

    [Fact]
    public void FailedNode_ShouldBlockItsDependents()
    {
        var gate = Condition("{{ 1 / 0 }}", Task(WorkflowStepStatus.Completed));
        var next = Pending((gate, "true"));

        Plan().Skipped[next].Should().Contain("failed");
    }

    [Fact]
    public void CancelledStep_ShouldLeaveItsDependentsWaiting()
    {
        var next = Pending((Task(WorkflowStepStatus.Cancelled), null));

        var plan = Plan();

        plan.Ready.Should().NotContain(next);
        plan.Skipped.Should().BeEmpty();
    }

    #endregion

    [Fact]
    public void RootTask_ShouldBeReadyAndACycleShouldWait()
    {
        var root = Pending();
        var a = Pending();
        var b = Pending((a, null));
        _edges.Add(new WorkflowEdgeDefinition { SourceStepId = b, TargetStepId = a });

        Plan().Ready.Should().Equal(root);
    }

    [Fact]
    public void GetUpstreamTasks_ShouldFollowEdgeOrderAndStopAtTasks()
    {
        var root = Task(WorkflowStepStatus.Completed);
        var first = Task(WorkflowStepStatus.Completed, null, root);
        var second = Task(WorkflowStepStatus.Completed, null, root);
        var target = Node(WorkflowNodeType.Merge, null, first, second);
        var last = Task(WorkflowStepStatus.Pending, null, target);

        WorkflowGraph.GetUpstreamTasks(last, _steps, _edges).Should().Equal(first, second);
    }

    private WorkflowRunPlan Plan()
    {
        WorkflowUpgrader.Upgrade(new WorkflowDefinition { Steps = [.. _steps.Values], Edges = [] });

        return WorkflowRunPlanner.Plan(Guid.CreateVersion7(), _start, _steps, _edges, _tasks, _now);
    }

    private void Finish(Guid id, WorkflowStepStatus status) => _tasks[id] = new WorkflowTaskState(status, _now);

    private Guid Task(WorkflowStepStatus status, string result = null, params Guid[] parents)
    {
        var id = Node(WorkflowNodeType.Task, null, parents);

        _tasks[id] = new WorkflowTaskState(status, _start, result);

        return id;
    }

    private Guid Pending(params (Guid Source, string Port)[] sources)
    {
        var id = Task(WorkflowStepStatus.Pending);

        _edges.AddRange(sources.Select(s => new WorkflowEdgeDefinition { SourceStepId = s.Source, TargetStepId = id, SourcePort = s.Port }));

        return id;
    }

    private Guid Condition(string expression, params Guid[] parents) => Node(WorkflowNodeType.Condition, JsonSerializer.Serialize(new { expression }), parents);

    private Guid OldCondition(string expression, params Guid[] parents)
    {
        var id = Node(WorkflowNodeType.Condition, null, parents);

        _steps[id].NodeConfigJson = JsonSerializer.Serialize(new { expression });
        WorkflowUpgrader.Upgrade(new WorkflowDefinition { Steps = [.. _steps.Values], Edges = [.. _edges] });

        return id;
    }

    // Keys come from the names when the steps are upgraded: task, task_2, condition...
    private Guid Node(WorkflowNodeType type, string config, params Guid[] parents)
    {
        var id = Guid.CreateVersion7();

        _steps[id] = new WorkflowStepDefinition { Id = id, NodeType = type, StepName = type.ToString(), Config = config == null ? null : JsonNode.Parse(config).AsObject() };
        _edges.AddRange(parents.Select((p, i) => new WorkflowEdgeDefinition { SourceStepId = p, TargetStepId = id, Order = i }));

        return id;
    }
}
