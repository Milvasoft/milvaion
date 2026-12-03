using FluentAssertions;
using Milvaion.Infrastructure.BackgroundServices;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;

namespace Milvaion.UnitTests.InfrastructureTests;

[Trait("Infrastructure Unit Tests", "Status tracker: which update of a batch wins for an occurrence.")]
public class StatusBatchDeduplicationTests
{
    private static readonly Guid _occurrenceId = Guid.NewGuid();

    private static JobStatusUpdateMessage Update(JobOccurrenceStatus status, int? attempt = null) => new()
    {
        OccurrenceId = _occurrenceId,
        Status = status,
        Attempt = attempt,
        EndTime = status == JobOccurrenceStatus.Running ? null : DateTime.UtcNow,
    };

    [Fact]
    public void LaterUpdate_Wins()
        => StatusTrackerService.DeduplicateByOccurrenceId([Update(JobOccurrenceStatus.Running), Update(JobOccurrenceStatus.Completed)])[_occurrenceId].Status.Should().Be(JobOccurrenceStatus.Completed);

    [Theory]
    [InlineData(JobOccurrenceStatus.Completed)]
    [InlineData(JobOccurrenceStatus.Failed)]
    [InlineData(JobOccurrenceStatus.TimedOut)]
    [InlineData(JobOccurrenceStatus.Cancelled)]
    public void RunningUpdateArrivingAfterTheFinalOne_DoesNotReplaceIt(JobOccurrenceStatus final)
    {
        // A worker back from an outage sends what it stored offline (Running) after its final status, or a heartbeat
        // overtakes the final status. Both land in one batch, in that order.
        var result = StatusTrackerService.DeduplicateByOccurrenceId([Update(final), Update(JobOccurrenceStatus.Running)]);

        result[_occurrenceId].Status.Should().Be(final);
    }

    [Fact]
    public void RunningUpdateOfANewerAttempt_StillReplacesTheFinalStatusOfAnOlderOne()
        => StatusTrackerService.DeduplicateByOccurrenceId([Update(JobOccurrenceStatus.Failed, 1), Update(JobOccurrenceStatus.Running, 2)])[_occurrenceId].Status.Should().Be(JobOccurrenceStatus.Running);

    [Fact]
    public void UpdateOfAnEarlierAttempt_NeverWins()
        => StatusTrackerService.DeduplicateByOccurrenceId([Update(JobOccurrenceStatus.Running, 2), Update(JobOccurrenceStatus.Completed, 1)])[_occurrenceId].Status.Should().Be(JobOccurrenceStatus.Running);
}
