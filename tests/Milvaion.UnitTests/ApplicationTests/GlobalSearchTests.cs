using FluentAssertions;
using Milvaion.Application.Features.Search;
using Milvaion.Application.Utils.PermissionManager;
using Milvasoft.Milvaion.Sdk.Models;

namespace Milvaion.UnitTests.ApplicationTests;

/// <summary>
/// The rules of the global search: what a term and a limit become, which kinds a caller may search, how workers match.
/// </summary>
[Trait("Application Unit Tests", "Global search unit tests.")]
public class GlobalSearchTests
{
    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(" a ", null)]
    [InlineData(" ab ", "ab")]
    [InlineData("order sync", "order sync")]
    public void NormalizeTerm_ShouldTrimAndRefuseShortTerms(string term, string expected)
    {
        GlobalSearch.NormalizeTerm(term).Should().Be(expected);
    }

    [Fact]
    public void NormalizeTerm_ShouldCutLongTerms()
    {
        GlobalSearch.NormalizeTerm(new string('x', 500)).Should().HaveLength(GlobalSearch.MaxTermLength);
    }

    [Theory]
    [InlineData(null, GlobalSearch.DefaultLimit)]
    [InlineData(0, 1)]
    [InlineData(-3, 1)]
    [InlineData(7, 7)]
    [InlineData(99, GlobalSearch.MaxLimit)]
    public void NormalizeLimit_ShouldStayInRange(int? limit, int expected)
    {
        GlobalSearch.NormalizeLimit(limit).Should().Be(expected);
    }

    [Fact]
    public void AllowedTypes_ShouldGiveEveryKindToSuperAdmin()
    {
        GlobalSearch.AllowedTypes(role => role == PermissionCatalog.App.SuperAdmin)
                    .Should().BeEquivalentTo(GlobalSearch.Permissions.Keys);
    }

    [Fact]
    public void AllowedTypes_ShouldFollowListPermissions()
    {
        var roles = new HashSet<string> { PermissionCatalog.WorkflowManagement.List, PermissionCatalog.KnowledgeBaseManagement.List };

        GlobalSearch.AllowedTypes(roles.Contains)
                    .Should().BeEquivalentTo([GlobalSearch.Types.Workflow, GlobalSearch.Types.Trigger, GlobalSearch.Types.KnowledgeBase]);

        GlobalSearch.AllowedTypes(_ => false).Should().BeEmpty();
    }

    [Fact]
    public void MatchWorkers_ShouldMatchNameOrIdAndPutPrefixesFirst()
    {
        var workers = new List<CachedWorker>
        {
            new() { WorkerId = "billing-worker", DisplayName = "Nightly Billing" },
            new() { WorkerId = "http-worker", DisplayName = "HTTP Worker" },
            new() { WorkerId = "bill-sync", DisplayName = null },
            null,
        };

        var hits = GlobalSearch.MatchWorkers(workers, "BILL", 5);

        hits.Select(h => h.Id).Should().Equal("bill-sync", "billing-worker");
        hits[0].Name.Should().Be("bill-sync");
        hits[0].Subtitle.Should().BeNull();
        hits[1].Name.Should().Be("Nightly Billing");
        hits[1].Subtitle.Should().Be("billing-worker");
        hits[1].Url.Should().Be("/workers/billing-worker");
        hits.Should().OnlyContain(h => h.Type == GlobalSearch.Types.Worker);
    }

    [Fact]
    public void MatchWorkers_ShouldRespectTheLimitAndEscapeIds()
    {
        var workers = Enumerable.Range(0, 8).Select(i => new CachedWorker { WorkerId = $"w {i}/x", DisplayName = $"Worker {i}" }).ToList();

        var hits = GlobalSearch.MatchWorkers(workers, "worker", 3);

        hits.Should().HaveCount(3);
        hits[0].Url.Should().Be("/workers/w%200%2Fx");
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("  ", null)]
    [InlineData("line one\nline two", "line one line two")]
    public void Shorten_ShouldMakeOneLine(string text, string expected)
    {
        GlobalSearch.Shorten(text).Should().Be(expected);
    }

    [Fact]
    public void Shorten_ShouldCutLongTexts()
    {
        var shortened = GlobalSearch.Shorten(new string('a', 200), 20);

        shortened.Should().HaveLength(20).And.EndWith("…");
    }
}
