using FluentAssertions;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowOverlapTests
{
    private static readonly DateTime _now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(WorkflowOverlapPolicy.Allow, null, 0, 0)]
    [InlineData(WorkflowOverlapPolicy.Skip, null, 0, 3)]
    [InlineData(WorkflowOverlapPolicy.Queue, null, 3, 0)]
    [InlineData(WorkflowOverlapPolicy.Skip, 3, 0, 1)]
    [InlineData(WorkflowOverlapPolicy.Queue, 3, 1, 0)]
    [InlineData(WorkflowOverlapPolicy.Queue, 9, 0, 0)]
    public void Decide_OneRunningAndThreeDue_ShouldFollowThePolicy(WorkflowOverlapPolicy policy, int? max, int waiting, int skipped)
    {
        var workflow = new Workflow { Id = Guid.CreateVersion7(), OverlapPolicy = policy, MaxConcurrentRuns = max };
        var runs = new[] { Run(workflow, WorkflowStatus.Running, 0), Run(workflow, WorkflowStatus.Pending, 1), Run(workflow, WorkflowStatus.Pending, 2), Run(workflow, WorkflowStatus.Pending, 3) };

        var decision = WorkflowOverlap.Decide(runs);

        decision.Waiting.Should().HaveCount(waiting);
        decision.Skipped.Should().HaveCount(skipped);
    }

    [Fact]
    public void Decide_ShouldStartTheRunThatWasDueFirstAndCountEachWorkflowByItself()
    {
        var workflow = new Workflow { Id = Guid.CreateVersion7(), OverlapPolicy = WorkflowOverlapPolicy.Queue };
        var other = new Workflow { Id = Guid.CreateVersion7(), OverlapPolicy = WorkflowOverlapPolicy.Queue };

        var late = Run(workflow, WorkflowStatus.Pending, 1);
        late.ScheduledAt = _now.AddMinutes(10);
        var early = Run(workflow, WorkflowStatus.Pending, 5);

        WorkflowOverlap.Decide([late, early, Run(other, WorkflowStatus.Pending, 0)]).Waiting.Should().Equal(late.Id);
    }

    [Theory]
    [InlineData(60, 59, false)]
    [InlineData(60, 61, true)]
    [InlineData(null, 9999, false)]
    public void HasMissedDeadline_ShouldCountFromWhenTheRunWasDue(int? deadline, int seconds, bool expected)
    {
        var run = Run(new Workflow { DeadlineSeconds = deadline }, WorkflowStatus.Pending, 0);

        WorkflowOverlap.HasMissedDeadline(run, _now.AddSeconds(seconds)).Should().Be(expected);

        run.ScheduledAt = _now.AddHours(1);
        WorkflowOverlap.HasMissedDeadline(run, _now.AddSeconds(seconds)).Should().BeFalse();

        run.ScheduledAt = null;
        run.DeadlineAlertedAt = _now;
        WorkflowOverlap.HasMissedDeadline(run, _now.AddSeconds(seconds)).Should().BeFalse("it is alerted once");
    }

    [Theory]
    [InlineData(WorkflowOverlapPolicy.Allow, null, "UTC", null, true)]
    [InlineData(WorkflowOverlapPolicy.Skip, 1, "Europe/Istanbul", 60, true)]
    [InlineData(WorkflowOverlapPolicy.Allow, 1, null, null, false)]
    [InlineData(WorkflowOverlapPolicy.Queue, 0, null, null, false)]
    [InlineData((WorkflowOverlapPolicy)9, null, null, null, false)]
    [InlineData(WorkflowOverlapPolicy.Allow, null, "Turkey Standard Time", null, false)]
    [InlineData(WorkflowOverlapPolicy.Allow, null, "Nowhere/City", null, false)]
    [InlineData(WorkflowOverlapPolicy.Allow, null, null, 0, false)]
    public void CreateValidator_ShouldCheckTheSettings(WorkflowOverlapPolicy policy, int? max, string timeZoneId, int? deadline, bool valid)
        => new CreateWorkflowCommandValidator().Validate(new CreateWorkflowCommand
        {
            Name = "W",
            OverlapPolicy = policy,
            MaxConcurrentRuns = max,
            TimeZoneId = timeZoneId,
            DeadlineSeconds = deadline,
            Steps = [new() { TempId = "a", StepName = "A", JobId = Guid.CreateVersion7() }],
        }).IsValid.Should().Be(valid);

    private static WorkflowRun Run(Workflow workflow, WorkflowStatus status, int minute)
        => new() { Id = Guid.CreateVersion7(), WorkflowId = workflow.Id, Workflow = workflow, Status = status, CreatedAt = _now.AddMinutes(minute) };
}
