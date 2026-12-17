using FluentAssertions;
using Fulow.Application.Features.Ai.Agent;
using Fulow.Domain;
using System.Security.Claims;
using Xunit;

namespace Fulow.UnitTests.ApplicationTests;

[Trait("Application Unit Tests", "When the background agent investigates and what it may do.")]
public class BackgroundAgentRulesTests
{
    private static readonly HashSet<string> _changing = ["set_job_active", "resolve_failures"];

    [Theory]
    [InlineData(null, null, 3, false)]
    [InlineData(1, 5, 3, true)]
    [InlineData(1, 5, 5, false)]
    [InlineData(22, 6, 23, true)]
    [InlineData(22, 6, 2, true)]
    [InlineData(22, 6, 12, false)]
    [InlineData(4, 4, 4, false)]
    public void IsQuiet_ShouldFollowTheHours_AcrossMidnight(int? from, int? to, int hour, bool quiet)
        => BackgroundAgentRules.IsQuiet(new AgentWatch { QuietFrom = from, QuietTo = to }, new DateTime(2026, 12, 17, hour, 30, 0, DateTimeKind.Utc)).Should().Be(quiet);

    [Theory]
    [InlineData(null, "anything", true)]
    [InlineData("nightly", "Job 'Nightly-Sync' failed", true)]
    [InlineData("nightly", "Job 'hourly' failed", false)]
    public void Matches_ShouldReadTheFilterAsText(string filter, string subject, bool matches)
        => BackgroundAgentRules.Matches(new AgentWatch { Filter = filter }, subject).Should().Be(matches);

    [Fact]
    public void DigestDue_ShouldComeOncePerDay_AfterItsHour()
    {
        var now = new DateTime(2026, 12, 17, 9, 0, 0, DateTimeKind.Utc);

        BackgroundAgentRules.DigestDue(new AgentSetting { IsEnabled = true, DigestHour = 8 }, now).Should().BeTrue();
        BackgroundAgentRules.DigestDue(new AgentSetting { IsEnabled = true, DigestHour = 10 }, now).Should().BeFalse();
        BackgroundAgentRules.DigestDue(new AgentSetting { IsEnabled = true, DigestHour = 8, LastDigestAt = now.AddHours(-1) }, now).Should().BeFalse();
        BackgroundAgentRules.DigestDue(new AgentSetting { IsEnabled = true, DigestHour = 8, LastDigestAt = now.AddDays(-1) }, now).Should().BeTrue();
        BackgroundAgentRules.DigestDue(new AgentSetting { IsEnabled = false, DigestHour = 8 }, now).Should().BeFalse();
    }

    [Fact]
    public void ReadProposal_ShouldTakeOnlyToolsThatChangeSomething()
    {
        var (tool, arguments, reason, error) = BackgroundAgentRules.ReadProposal("""{"tool":"set_job_active","arguments":{"jobId":"x","isActive":false},"reason":" It keeps failing. "}""", _changing);

        error.Should().BeNull();
        tool.Should().Be("set_job_active");
        arguments.Should().Contain("\"isActive\":false");
        reason.Should().Be("It keeps failing.");

        BackgroundAgentRules.ReadProposal("""{"tool":"list_jobs","arguments":{},"reason":"r"}""", _changing).Error.Should().NotBeNull();
        BackgroundAgentRules.ReadProposal("""{"tool":"delete_job","arguments":{},"reason":"r"}""", _changing).Error.Should().NotBeNull();
        BackgroundAgentRules.ReadProposal("""{"tool":"set_job_active","arguments":"x","reason":"r"}""", _changing).Error.Should().NotBeNull();
        BackgroundAgentRules.ReadProposal("""{"tool":"set_job_active","arguments":{}}""", _changing).Error.Should().NotBeNull();
        BackgroundAgentRules.ReadProposal("not json", _changing).Error.Should().NotBeNull();
    }

    [Fact]
    public void AgentIdentity_ShouldOnlyRead_AndOnlyInsideItsScope()
    {
        AgentIdentity.Permissions.Should().NotBeEmpty().And.OnlyContain(p => p.EndsWith(".List") || p.EndsWith(".Detail"));
        AgentIdentity.Current.Should().BeNull();

        using (AgentIdentity.Enter())
        {
            AgentIdentity.Current.IsInRole("ScheduledJobManagement.List").Should().BeTrue();
            AgentIdentity.Current.IsInRole("ScheduledJobManagement.Update").Should().BeFalse();
            AgentIdentity.Current.IsInRole("App.SuperAdmin").Should().BeFalse();
            AgentIdentity.Current.FindFirstValue(ClaimTypes.Name).Should().Be(AgentIdentity.Name);
        }

        AgentIdentity.Current.Should().BeNull();
    }
}
