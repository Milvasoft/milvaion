using FluentAssertions;
using Fulow.Application.Features.FailedOccurrences.GetFailedOccurrenceGroups;
using Milvasoft.Fulow.Sdk.Domain;

namespace Fulow.UnitTests.ApplicationTests;

public class FailedOccurrenceGroupsTests
{
    private static readonly DateTime _now = new(2026, 12, 4, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Group_ShouldPutErrorsTogetherThatDifferOnlyInAnIdOrATime()
    {
        var groups = GetFailedOccurrenceGroupsQueryHandler.Group(
        [
            Failure("PostStatsJob", "PermanentJobError: 400 (100/33): Object with ID '18111258446362746' does not exist\n   at a()", 3),
            Failure("AutomationRuleCheckJob", "PermanentJobError: 400 (100/33): Object with ID '17841440862045531' does not exist\n   at b()", 1),
            Failure("PostFirstCommentJob", "404: Unable to obtain activity for urn:li:share:7539675907771363328", 2),
        ]);

        groups.Should().HaveCount(2);
        groups[0].Count.Should().Be(2);
        groups[0].Error.Should().Be("PermanentJobError: 400 (100/33): Object with ID '17841440862045531' does not exist", "the newest one is shown, without its stack trace");
        groups[0].Jobs.Should().BeEquivalentTo("PostStatsJob", "AutomationRuleCheckJob");
        groups[0].FirstFailedAt.Should().BeBefore(groups[0].LastFailedAt);
        groups[0].Ids.Should().HaveCount(2).And.OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData("Graph API 400 (190/460): x", "Graph API 400 (100/33): x")]
    [InlineData("media_publish 2207006", "media_publish 2207050")]
    [InlineData(null, "boom")]
    public void Group_ShouldKeepDifferentErrorsApart(string first, string second)
        => GetFailedOccurrenceGroupsQueryHandler.Group([Failure("a", first, 1), Failure("a", second, 2)]).Should().HaveCount(2);

    [Fact]
    public void Group_ShouldLimitTheIds_AndStillCountEverything()
    {
        var groups = GetFailedOccurrenceGroupsQueryHandler.Group([.. Enumerable.Range(0, GetFailedOccurrenceGroupsQueryHandler.MaxIds + 50).Select(i => Failure("a", i < 10 ? "rare" : "often", i))]);

        groups.Sum(g => g.Count).Should().Be(GetFailedOccurrenceGroupsQueryHandler.MaxIds + 50);
        groups.Sum(g => g.Ids.Count).Should().Be(GetFailedOccurrenceGroupsQueryHandler.MaxIds);
        groups[0].Error.Should().Be("often");
    }

    private static FailedOccurrence Failure(string job, string exception, int hoursAgo) => new() { Id = Guid.CreateVersion7(), JobDisplayName = job, Exception = exception, FailedAt = _now.AddHours(-hoursAgo) };
}
