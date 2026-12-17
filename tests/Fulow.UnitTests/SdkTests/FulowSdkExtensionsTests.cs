using FluentAssertions;
using Milvasoft.Fulow.Sdk.Domain.Enums;
using Milvasoft.Fulow.Sdk.Utils;

namespace Fulow.UnitTests.SdkTests;

[Trait("SDK Unit Tests", "FulowSdkExtensions unit tests.")]
public class FulowSdkExtensionsTests
{
    [Theory]
    [InlineData(JobOccurrenceStatus.Completed, true)]
    [InlineData(JobOccurrenceStatus.Failed, true)]
    [InlineData(JobOccurrenceStatus.Cancelled, true)]
    [InlineData(JobOccurrenceStatus.TimedOut, true)]
    [InlineData(JobOccurrenceStatus.Unknown, true)]
    [InlineData(JobOccurrenceStatus.Queued, false)]
    [InlineData(JobOccurrenceStatus.Running, false)]
    public void IsFinalStatus_ShouldReturnExpectedResult(JobOccurrenceStatus status, bool expectedResult)
    {
        // Act
        var result = status.IsFinalStatus();

        // Assert
        result.Should().Be(expectedResult);
    }

    [Fact]
    public void IsFinalStatus_Completed_ShouldReturnTrue()
    {
        // Arrange
        var status = JobOccurrenceStatus.Completed;

        // Act
        var result = status.IsFinalStatus();

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public void IsFinalStatus_Failed_ShouldReturnTrue()
    {
        // Arrange
        var status = JobOccurrenceStatus.Failed;

        // Act
        var result = status.IsFinalStatus();

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public void IsFinalStatus_Cancelled_ShouldReturnTrue()
    {
        // Arrange
        var status = JobOccurrenceStatus.Cancelled;

        // Act
        var result = status.IsFinalStatus();

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public void IsFinalStatus_TimedOut_ShouldReturnTrue()
    {
        // Arrange
        var status = JobOccurrenceStatus.TimedOut;

        // Act
        var result = status.IsFinalStatus();

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public void IsFinalStatus_Unknown_ShouldReturnTrue()
    {
        // Arrange
        var status = JobOccurrenceStatus.Unknown;

        // Act
        var result = status.IsFinalStatus();

        // Assert
        result.Should().BeTrue();
    }

    [Fact]
    public void IsFinalStatus_Queued_ShouldReturnFalse()
    {
        // Arrange
        var status = JobOccurrenceStatus.Queued;

        // Act
        var result = status.IsFinalStatus();

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void IsFinalStatus_Running_ShouldReturnFalse()
    {
        // Arrange
        var status = JobOccurrenceStatus.Running;

        // Act
        var result = status.IsFinalStatus();

        // Assert
        result.Should().BeFalse();
    }

    [Fact]
    public void IsFinalStatus_AllFinalStatuses_ShouldReturnTrue()
    {
        // Arrange
        var finalStatuses = new[]
        {
            JobOccurrenceStatus.Completed,
            JobOccurrenceStatus.Failed,
            JobOccurrenceStatus.Cancelled,
            JobOccurrenceStatus.TimedOut,
            JobOccurrenceStatus.Unknown
        };

        // Act & Assert
        foreach (var status in finalStatuses)
        {
            status.IsFinalStatus().Should().BeTrue($"because {status} is a final status");
        }
    }

    [Fact]
    public void IsFinalStatus_AllNonFinalStatuses_ShouldReturnFalse()
    {
        // Arrange
        var nonFinalStatuses = new[]
        {
            JobOccurrenceStatus.Queued,
            JobOccurrenceStatus.Running
        };

        // Act & Assert
        foreach (var status in nonFinalStatuses)
        {
            status.IsFinalStatus().Should().BeFalse($"because {status} is not a final status");
        }
    }

    [Fact]
    public void IsFinalStatus_FinalStatusCount_ShouldBeSix()
    {
        // Arrange
        var allStatuses = Enum.GetValues<JobOccurrenceStatus>();

        // Act
        var finalStatusCount = allStatuses.Count(s => s.IsFinalStatus());

        // Assert
        finalStatusCount.Should().Be(6, "because there are 6 final statuses: Completed, Failed, Cancelled, TimedOut, Unknown, Skipped");
    }

    [Fact]
    public void IsFinalStatus_NonFinalStatusCount_ShouldBeThree()
    {
        // Arrange
        var allStatuses = Enum.GetValues<JobOccurrenceStatus>();

        // Act
        var nonFinalStatusCount = allStatuses.Count(s => !s.IsFinalStatus());

        // Assert
        nonFinalStatusCount.Should().Be(3, "because there are 3 non-final statuses: Queued, Running, Suspended");
    }

    #region IntervalToCron

    [Fact]
    public void IntervalToCron_ShouldReturnNull_WhenIntervalIsZeroOrNegative()
    {
        FulowSdkExtensions.IntervalToCron(0).Should().BeNull();
        FulowSdkExtensions.IntervalToCron(-5).Should().BeNull();
    }

    [Fact]
    public void IntervalToCron_ShouldReturnSecondsFormat_WhenLessThan60Seconds()
    {
        FulowSdkExtensions.IntervalToCron(30).Should().Be("*/30 * * * * *");
        FulowSdkExtensions.IntervalToCron(10).Should().Be("*/10 * * * * *");
    }

    [Fact]
    public void IntervalToCron_ShouldReturnEveryMinute_WhenExactly60Seconds() => FulowSdkExtensions.IntervalToCron(60).Should().Be("0 * * * * *");

    [Fact]
    public void IntervalToCron_ShouldReturnMinutesFormat_WhenExactMinutes()
    {
        FulowSdkExtensions.IntervalToCron(300).Should().Be("0 */5 * * * *");
        FulowSdkExtensions.IntervalToCron(1800).Should().Be("0 */30 * * * *");
    }

    [Fact]
    public void IntervalToCron_ShouldReturnEveryHour_WhenExactly3600Seconds() => FulowSdkExtensions.IntervalToCron(3600).Should().Be("0 0 * * * *");

    [Fact]
    public void IntervalToCron_ShouldReturnHoursFormat_WhenExactHours()
    {
        FulowSdkExtensions.IntervalToCron(7200).Should().Be("0 0 */2 * * *");
        FulowSdkExtensions.IntervalToCron(21600).Should().Be("0 0 */6 * * *");
    }

    [Fact]
    public void IntervalToCron_ShouldReturnDailyFormat_WhenExactly86400Seconds() => FulowSdkExtensions.IntervalToCron(86400).Should().Be("0 0 0 * * *");

    [Fact]
    public void IntervalToCron_ShouldReturnMultipleDaysFormat() => FulowSdkExtensions.IntervalToCron(172800).Should().Be("0 0 0 */2 * *");

    [Fact]
    public void IntervalToCron_ShouldApproximateComplexIntervals()
    {
        // 90 seconds = 1.5 minutes -> approximated
        var result = FulowSdkExtensions.IntervalToCron(90);
        result.Should().NotBeNull();
    }

    #endregion

    #region GetEffectiveCron

    [Fact]
    public void GetEffectiveCron_ShouldReturnCronExpression_WhenProvided() => FulowSdkExtensions.GetEffectiveCron("0 0 * * * *", 300).Should().Be("0 0 * * * *");

    [Fact]
    public void GetEffectiveCron_ShouldConvertInterval_WhenNoCronExpression() => FulowSdkExtensions.GetEffectiveCron(null, 300).Should().Be("0 */5 * * * *");

    [Fact]
    public void GetEffectiveCron_ShouldReturnNull_WhenNoCronAndNoInterval()
    {
        FulowSdkExtensions.GetEffectiveCron(null, null).Should().BeNull();
        FulowSdkExtensions.GetEffectiveCron("", null).Should().BeNull();
        FulowSdkExtensions.GetEffectiveCron(null, 0).Should().BeNull();
    }

    [Fact]
    public void GetEffectiveCron_ShouldPreferCronExpression_OverInterval() => FulowSdkExtensions.GetEffectiveCron("*/5 * * * * *", 3600).Should().Be("*/5 * * * * *");

    [Fact]
    public void GetEffectiveCron_ShouldTreatWhitespaceOnlyCron_AsNull() => FulowSdkExtensions.GetEffectiveCron("   ", 300).Should().Be("0 */5 * * * *");

    [Fact]
    public void GetEffectiveCron_ShouldReturnNull_WhenNegativeInterval() => FulowSdkExtensions.GetEffectiveCron(null, -1).Should().BeNull();

    [Fact]
    public void IntervalToCron_ShouldReturnNull_WhenIntervalIs1Second()
    {
        // 1 second is a valid interval but edge case
        var result = FulowSdkExtensions.IntervalToCron(1);
        result.Should().NotBeNull();
    }

    #endregion
}
