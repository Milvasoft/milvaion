using FluentAssertions;
using Milvaion.Infrastructure.Services.IssueTracking;
using Milvasoft.Milvaion.Sdk.Domain;
using System.Security.Cryptography;
using System.Text;

namespace Milvaion.UnitTests.InfrastructureTests;

[Trait("Infrastructure Unit Tests", "Jira issues of failed executions.")]
public class IssueTrackerTests
{
    private static string Sign(string secret, byte[] body) => "sha256=" + Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), body)).ToLowerInvariant();

    [Fact]
    public void Signature_ShouldMatch_OnlyTheBodyItWasMadeFor()
    {
        var body = Encoding.UTF8.GetBytes("""{"webhookEvent":"jira:issue_updated"}""");

        IssueTracker.SignatureMatches("s3cret", Sign("s3cret", body), body).Should().BeTrue();
        IssueTracker.SignatureMatches("s3cret", Sign("s3cret", body).ToUpperInvariant().Replace("SHA256=", "sha256="), body).Should().BeTrue();
        IssueTracker.SignatureMatches("other", Sign("s3cret", body), body).Should().BeFalse();
        IssueTracker.SignatureMatches("s3cret", Sign("s3cret", body), [.. body, 32]).Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("sha256=nothex")]
    [InlineData("sha1=00")]
    public void Signature_ThatIsMissingOrMalformed_ShouldNotMatch(string signature)
        => IssueTracker.SignatureMatches("s3cret", signature, [1, 2, 3]).Should().BeFalse();

    [Fact]
    public void Summary_ShouldName_TheJobAndTheFirstLineOfTheError_InOneLine()
    {
        var failure = new FailedOccurrence { JobDisplayName = "Nightly export", Exception = "System.TimeoutException: The database did not answer\r\n   at Export.Run()" };

        IssueTracker.SummaryOf(failure).Should().Be("Nightly export failed: System.TimeoutException: The database did not answer");
    }

    [Fact]
    public void Summary_ShouldStay_WithinJirasLimit()
    {
        var failure = new FailedOccurrence { JobNameInWorker = "Job", Exception = new string('x', 1000) };

        var summary = IssueTracker.SummaryOf(failure);

        summary.Length.Should().Be(255);
        summary.Should().EndWith("...");
    }

    [Fact]
    public void Description_ShouldCarry_TheLinkAndTheError_WithoutBreakingOutOfTheNoformatBlock()
    {
        var failure = new FailedOccurrence { JobDisplayName = "Export", Exception = "boom {noformat} *bold*", FailedAt = new DateTime(2026, 12, 12, 10, 0, 0, DateTimeKind.Utc), WorkerId = "w1" };

        var text = IssueTracker.DescriptionOf(failure, "https://milvaion.example.com/failed-executions/1");

        text.Should().Contain("*In Milvaion:* https://milvaion.example.com/failed-executions/1")
            .And.Contain("2026-12-12 10:00:00 UTC")
            .And.Contain("boom { noformat} *bold*");
        text.Split("{noformat}").Length.Should().Be(3);
    }

    [Theory]
    [InlineData("https://acme.atlassian.net", "OPS-12", "https://acme.atlassian.net/browse/OPS-12")]
    [InlineData("https://jira.example.com/", "OPS-12", "https://jira.example.com/browse/OPS-12")]
    [InlineData(null, "OPS-12", null)]
    public void BrowseUrl_ShouldPointAtTheIssue(string baseUrl, string key, string expected)
        => IssueTracker.BrowseUrl(baseUrl, key).Should().Be(expected);
}
