using FluentAssertions;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Domain.Enums;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class WorkflowChildRunsTests
{
    [Theory]
    [InlineData(WorkflowStatus.Completed)]
    [InlineData(WorkflowStatus.PartiallyCompleted)]
    public void SucceededRun_ShouldCompleteTheStep_OnSuccess(WorkflowStatus status)
        => WorkflowChildRuns.GetParentOutcome(status, "ignored").Should().Be((WorkflowStepStatus.Completed, WorkflowRunPlanner.SuccessPort, (string)null));

    [Fact]
    public void FailedRun_ShouldFailTheStep_OnError_WithTheRunsError()
    {
        WorkflowChildRuns.GetParentOutcome(WorkflowStatus.Failed, "Step 'x' failed.").Should().Be((WorkflowStepStatus.Failed, WorkflowRunPlanner.ErrorPort, "Step 'x' failed."));
        WorkflowChildRuns.GetParentOutcome(WorkflowStatus.Failed, null).Error.Should().Be("The run ended Failed.");
    }

    [Fact]
    public void CancelledRun_ShouldFailTheStep_OnError_SayingItWasCancelled()
    {
        WorkflowChildRuns.GetParentOutcome(WorkflowStatus.Cancelled, "not needed").Should().Be((WorkflowStepStatus.Failed, WorkflowRunPlanner.ErrorPort, "The run ended Cancelled: not needed"));
        WorkflowChildRuns.GetParentOutcome(WorkflowStatus.Cancelled, " ").Error.Should().Be("The run ended Cancelled.");
    }

    [Fact]
    public void LongError_ShouldBeCut()
        => WorkflowChildRuns.GetParentOutcome(WorkflowStatus.Failed, new string('x', 5000)).Error.Should().HaveLength(WorkflowChildRuns.MaxErrorLength);
}
