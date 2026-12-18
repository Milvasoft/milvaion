using FluentAssertions;
using Fulow.Application.Utils.Scheduling;
using Milvasoft.Fulow.Sdk.Models;

namespace Fulow.UnitTests.ApplicationTests.Scheduling;

/// <summary>
/// A restart must not turn into one alert per worker instance and one per overdue job.
/// </summary>
public class RestartAlertRulesTests
{
    private static readonly DateTime _now = new(2026, 12, 9, 19, 27, 26, DateTimeKind.Utc);

    private static RestartAlertRules.Misfire Misfire(string name, int secondsLate, int? projectId = 1)
        => new(Guid.CreateVersion7(), name, projectId, _now.AddSeconds(-secondsLate));

    private static CachedWorker Worker(params (string Id, int SecondsSinceHeartbeat)[] instances) => new()
    {
        WorkerId = "dump-worker-01",
        Instances = [.. instances.Select(i => new WorkerInstance { InstanceId = i.Id, LastHeartbeat = _now.AddSeconds(-i.SecondsSinceHeartbeat) })]
    };

    [Fact]
    public void IsBack_ShouldBeTrue_WhenTheWorkerCameBackUnderANewInstance()
        => RestartAlertRules.IsBack(Worker(("old", 115), ("new", 5)), _now, 60).Should().BeTrue();

    [Fact]
    public void IsBack_ShouldBeFalse_WhenOnlyTheDeadInstanceIsThere()
        => RestartAlertRules.IsBack(Worker(("old", 115)), _now, 60).Should().BeFalse();

    [Fact]
    public void IsBack_ShouldBeTrue_WhenTheSameInstanceSendsHeartbeatsAgain()
        => RestartAlertRules.IsBack(Worker(("old", 5)), _now, 60).Should().BeTrue();

    [Fact]
    public void IsBack_ShouldBeFalse_WhenTheOtherInstanceIsDeadToo()
        => RestartAlertRules.IsBack(Worker(("old", 115), ("other", 90)), _now, 60).Should().BeFalse();

    [Fact]
    public void IsBack_ShouldBeFalse_WhenTheWorkerIsGone()
        => RestartAlertRules.IsBack(null, _now, 60).Should().BeFalse();

    [Fact]
    public void BuildMisfireAlerts_ShouldAlertEachJob_WhenOnlyAFewMissed()
    {
        var alerts = RestartAlertRules.BuildMisfireAlerts([Misfire("Dump - EmbedDumpsJob", 146), Misfire("Dump - StepDateReminderJob", 146)], _now);

        alerts.Should().HaveCount(2);
        alerts.Should().OnlyContain(a => a.Title == "Job misfired");
        alerts[0].Message.Should().Contain("Dump - EmbedDumpsJob").And.Contain("late by 146s");
    }

    [Fact]
    public void BuildMisfireAlerts_ShouldSendOneSummary_WhenManyMissedTogether()
    {
        var misfires = Enumerable.Range(1, 12).Select(i => Misfire($"Job {i:00}", 146)).ToList();

        var alerts = RestartAlertRules.BuildMisfireAlerts(misfires, _now);

        alerts.Should().ContainSingle();
        alerts[0].Title.Should().Be("Jobs misfired");
        alerts[0].Message.Should().StartWith("12 job runs").And.Contain("Job 01").And.Contain("Job 10").And.Contain("and 2 more").And.NotContain("Job 11");
        alerts[0].ActionLink.Should().Be("/jobs");
    }

    [Fact]
    public void BuildMisfireAlerts_ShouldSendOneSummaryPerProject()
    {
        var misfires = new[] { Misfire("A", 100, 1), Misfire("B", 100, 1), Misfire("C", 100, 2), Misfire("D", 100, 2) };

        var alerts = RestartAlertRules.BuildMisfireAlerts(misfires, _now);

        alerts.Should().HaveCount(2);
        alerts.Select(a => a.ProjectId).Should().BeEquivalentTo([1, 2]);
    }

    [Fact]
    public void BuildMisfireAlerts_ShouldSendNothing_WhenNothingMissed()
        => RestartAlertRules.BuildMisfireAlerts([], _now).Should().BeEmpty();

    [Theory]
    [InlineData(1, 61)]
    [InlineData(60, 120)]
    [InlineData(0, 60)]
    public void OutageGap_ShouldAllowOneOrdinaryPollingSleepOnTopOfTheGrace(int pollingSeconds, int expectedSeconds)
        => MisfireRules.OutageGap(TimeSpan.FromSeconds(pollingSeconds)).Should().Be(TimeSpan.FromSeconds(expectedSeconds));
}
