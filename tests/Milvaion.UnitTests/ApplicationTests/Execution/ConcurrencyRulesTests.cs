using FluentAssertions;
using Milvaion.Application.Execution;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;

namespace Milvaion.UnitTests.ApplicationTests.Execution;

public class ConcurrencyRulesTests
{
    private static readonly DateTime _now = new(2026, 12, 16, 22, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void UsesGate_ShouldLeaveOldJobsAlone()
    {
        ConcurrencyRules.UsesGate(new ScheduledJob { ConcurrentExecutionPolicy = ConcurrentExecutionPolicy.Skip }).Should().BeFalse();
        ConcurrencyRules.UsesGate(new ScheduledJob { ConcurrentExecutionPolicy = ConcurrentExecutionPolicy.Queue }).Should().BeFalse();
        ConcurrencyRules.UsesGate(new ScheduledJob { ConcurrencyKey = "{{ input.id }}" }).Should().BeTrue();
        ConcurrencyRules.UsesGate(new ScheduledJob { MaxConcurrentRuns = 3 }).Should().BeTrue();
        ConcurrencyRules.UsesGate(new ScheduledJob { ConcurrencyGroup = "erp-api" }).Should().BeTrue();
        ConcurrencyRules.UsesGate(new ScheduledJob { ConcurrentExecutionPolicy = ConcurrentExecutionPolicy.CancelNewest }).Should().BeTrue();
        ConcurrencyRules.UsesGate(new ScheduledJob { RateLimits = [new RateLimitUse { Name = "stripe" }] }).Should().BeTrue();
    }

    [Theory]
    [InlineData("{{ input.customerId }}", """{"customerId":"c-42"}""", "c-42")]
    [InlineData("{{ input.n }}", """{"n":7}""", "7")]
    [InlineData("tenant-{{ input.t }}", """{"t":"a"}""", "tenant-a")]
    [InlineData("fixed", null, "fixed")]
    [InlineData("{{ input.missing }}", "{}", "")]
    [InlineData("{{ 1 + }}", "{}", ConcurrencyRules.KeyErrorValue)]
    [InlineData(null, "{}", null)]
    public void EvaluateKey_ShouldReadTheInput(string expression, string input, string expected)
        => ConcurrencyRules.EvaluateKey(expression, input).Should().Be(expected);

    [Fact]
    public void Scope_ShouldHashLongKeysAndKeepJobsApart()
    {
        var job = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();

        ConcurrencyRules.Scope(job, "a").Should().NotBe(ConcurrencyRules.Scope(other, "a"));
        ConcurrencyRules.Scope(job, null).Should().Be(job.ToString("N"));

        var longKey = new string('x', 2000);
        var scope = ConcurrencyRules.Scope(job, longKey);
        scope.Length.Should().BeLessThanOrEqualTo(ConcurrencyRules.MaxScopeLength);
        scope.Should().Be(ConcurrencyRules.Scope(job, longKey), "the same key always lands in the same scope");
    }

    [Theory]
    [InlineData(ConcurrentExecutionPolicy.Queue, 0, 1, GateVerdict.Admit)]
    [InlineData(ConcurrentExecutionPolicy.Queue, 1, 1, GateVerdict.Hold)]
    [InlineData(ConcurrentExecutionPolicy.GroupRoundRobin, 2, 2, GateVerdict.Hold)]
    [InlineData(ConcurrentExecutionPolicy.Skip, 1, 1, GateVerdict.Skip)]
    [InlineData(ConcurrentExecutionPolicy.CancelNewest, 3, 3, GateVerdict.Cancel)]
    [InlineData(ConcurrentExecutionPolicy.CancelInProgress, 1, 1, GateVerdict.AdmitAndCancelOldest)]
    [InlineData(ConcurrentExecutionPolicy.CancelInProgress, 1, 2, GateVerdict.Admit)]
    public void Decide_ShouldFollowThePolicyPerScope(ConcurrentExecutionPolicy policy, int active, int limit, GateVerdict expected)
        => ConcurrencyRules.Decide(policy, active, limit, 0, null, false).Should().Be(expected);

    [Fact]
    public void Decide_ShouldHonourTheGroupAndTheQueue()
    {
        ConcurrencyRules.Decide(ConcurrentExecutionPolicy.Queue, 0, 1, 5, 5, false).Should().Be(GateVerdict.Hold, "the group is full");
        ConcurrencyRules.Decide(ConcurrentExecutionPolicy.Queue, 0, 1, 4, 5, false).Should().Be(GateVerdict.Admit);
        ConcurrencyRules.Decide(ConcurrentExecutionPolicy.Queue, 0, 1, 0, null, true).Should().Be(GateVerdict.Hold, "older runs wait");
        ConcurrencyRules.Decide(ConcurrentExecutionPolicy.CancelInProgress, 0, 1, 5, 5, false).Should().Be(GateVerdict.Hold, "cancelling its own key cannot free the group");
    }

    [Fact]
    public void ReleaseOrder_ShouldTakeTurnsBetweenKeysForRoundRobin()
    {
        var waiting = new[]
        {
            (Scope: "a", At: _now.AddSeconds(1)),
            (Scope: "a", At: _now.AddSeconds(2)),
            (Scope: "a", At: _now.AddSeconds(3)),
            (Scope: "b", At: _now.AddSeconds(4)),
            (Scope: "c", At: _now.AddSeconds(5)),
        };

        var order = ConcurrencyRules.ReleaseOrder(waiting, w => w.Scope, w => w.At, _ => true).Select(w => w.Scope);
        order.Should().Equal("a", "b", "c", "a", "a");

        var fifo = ConcurrencyRules.ReleaseOrder(waiting, w => w.Scope, w => w.At, _ => false).Select(w => w.Scope);
        fifo.Should().Equal("a", "a", "a", "b", "c");
    }

    [Fact]
    public void Validation_ShouldRejectBadSettings()
    {
        ExecutionControlValidation.CheckConcurrency("{{ input.id }}", 5, "erp-api").Should().BeNull();
        ExecutionControlValidation.CheckConcurrency("{{ input. }}", null, null).Should().NotBeNull();
        ExecutionControlValidation.CheckConcurrency(null, 0, null).Should().NotBeNull();
        ExecutionControlValidation.CheckConcurrency(null, null, "ERP API").Should().NotBeNull();

        ExecutionControlValidation.CheckRateLimits([new RateLimitUse { Name = "stripe-api", Units = 2 }]).Should().BeNull();
        ExecutionControlValidation.CheckRateLimits([new RateLimitUse { Name = "stripe-api", Units = 0 }]).Should().NotBeNull();
        ExecutionControlValidation.CheckRateLimits([new RateLimitUse { Name = "a" }, new RateLimitUse { Name = "a" }]).Should().NotBeNull();
    }

    [Fact]
    public void WorkflowDecide_ShouldCountEachKeyByItself()
    {
        var workflow = new Workflow { Id = Guid.CreateVersion7(), OverlapPolicy = WorkflowOverlapPolicy.Queue, ConcurrencyKey = "{{ input.customer }}" };

        var runningA = Run(workflow, WorkflowStatus.Running, 0, """{"customer":"a"}""");
        var pendingA = Run(workflow, WorkflowStatus.Pending, 1, """{"customer":"a"}""");
        var pendingB = Run(workflow, WorkflowStatus.Pending, 2, """{"customer":"b"}""");

        var decision = WorkflowOverlap.Decide([runningA, pendingA, pendingB]);

        decision.Waiting.Should().Equal(pendingA.Id);
        decision.Skipped.Should().BeEmpty();
    }

    [Fact]
    public void WorkflowDecide_CancelInProgress_ShouldCancelTheOldestRunOfTheKey()
    {
        var workflow = new Workflow { Id = Guid.CreateVersion7(), OverlapPolicy = WorkflowOverlapPolicy.CancelInProgress, ConcurrencyKey = "{{ input.doc }}" };

        var running = Run(workflow, WorkflowStatus.Running, 0, """{"doc":"x"}""");
        var newer = Run(workflow, WorkflowStatus.Pending, 1, """{"doc":"x"}""");
        var otherKey = Run(workflow, WorkflowStatus.Running, 0, """{"doc":"y"}""");

        var decision = WorkflowOverlap.Decide([running, newer, otherKey]);

        decision.CancelRunning.Should().Equal(running.Id);
        decision.Waiting.Should().BeEmpty();
        decision.Skipped.Should().BeEmpty();
    }

    [Fact]
    public void WorkflowDecide_SharedGroup_ShouldLimitRunsAcrossWorkflows()
    {
        var first = new Workflow { Id = Guid.CreateVersion7(), ProjectId = 1, OverlapPolicy = WorkflowOverlapPolicy.Allow, ConcurrencyGroup = "erp-api" };
        var second = new Workflow { Id = Guid.CreateVersion7(), ProjectId = 1, OverlapPolicy = WorkflowOverlapPolicy.Queue, MaxConcurrentRuns = 10, ConcurrencyGroup = "erp-api" };

        var runs = new[]
        {
            Run(first, WorkflowStatus.Running, 0),
            Run(first, WorkflowStatus.Pending, 1),
            Run(second, WorkflowStatus.Pending, 2),
            Run(second, WorkflowStatus.Pending, 3),
        };

        var group = ConcurrencyRules.GroupScope(1, "erp-api");
        var decision = WorkflowOverlap.Decide(runs, new Dictionary<string, int> { [group] = 2 }, new Dictionary<string, int> { [group] = 0 });

        decision.Waiting.Should().HaveCount(2, "one running and one starting fill the group of two");
        decision.Waiting.Should().Contain([runs[2].Id, runs[3].Id]);
    }

    [Fact]
    public void WorkflowDecide_WithoutKeyOrGroup_ShouldBehaveAsBefore()
    {
        var workflow = new Workflow { Id = Guid.CreateVersion7(), OverlapPolicy = WorkflowOverlapPolicy.Skip };
        var (waiting, skipped) = WorkflowOverlap.Decide([Run(workflow, WorkflowStatus.Running, 0), Run(workflow, WorkflowStatus.Pending, 1)]);

        waiting.Should().BeEmpty();
        skipped.Should().HaveCount(1);
    }

    private static WorkflowRun Run(Workflow workflow, WorkflowStatus status, int minutes, string input = null) => new()
    {
        Id = Guid.CreateVersion7(),
        ProjectId = workflow.ProjectId,
        WorkflowId = workflow.Id,
        Workflow = workflow,
        Status = status,
        Input = input,
        CreatedAt = _now.AddMinutes(minutes),
    };
}
