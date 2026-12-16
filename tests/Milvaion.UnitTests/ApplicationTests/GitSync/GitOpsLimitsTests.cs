using FluentAssertions;
using Milvaion.Application.GitSync;
using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.GitSync;

[Trait("Application Unit Tests", "Rate limits, concurrency groups and the limit settings of jobs and workflows in Git sync.")]
public class GitOpsLimitsTests
{
    private static RateLimit Limit(string name) => new() { Id = Guid.NewGuid(), Name = name, Limit = 100, Window = RateLimitWindow.Minute, PerKey = true, Description = "Stripe" };

    private static ConcurrencyLimit Group(string name) => new() { Id = Guid.NewGuid(), Name = name, MaxRuns = 5 };

    [Fact]
    public void Limits_ShouldGetTheirOwnFolders()
    {
        var snapshot = GitOpsFormat.FromProject([], [], [], [], [Limit("stripe-api")], [Group("erp-db")]);

        GitOpsFormat.ToFiles(snapshot).Select(f => f.Path).Should().Equal("milvaion.json", "concurrency-groups/erp-db.json", "rate-limits/stripe-api.json");
    }

    [Fact]
    public void Limits_ShouldReadBackWithTheSameHash()
    {
        var limit = Limit("stripe-api");
        var group = Group("erp-db");
        var snapshot = GitOpsFormat.FromProject([], [], [], [], [limit], [group]);

        var read = GitOpsFormat.Read(GitOpsFormat.ToFiles(snapshot));

        read.Errors.Should().BeEmpty();
        read.Items[$"ratelimit:{limit.Id}"].Hash.Should().Be(snapshot.Items[$"ratelimit:{limit.Id}"].Hash);
        read.Items[$"concurrencylimit:{group.Id}"].Hash.Should().Be(snapshot.Items[$"concurrencylimit:{group.Id}"].Hash);

        var spec = (GitRateLimitSpec)read.Items[$"ratelimit:{limit.Id}"].Spec;
        spec.Window.Should().Be(RateLimitWindow.Minute);
        spec.PerKey.Should().BeTrue();
    }

    [Fact]
    public void Job_ShouldCarryItsConcurrencyAndRateLimitSettings()
    {
        var job = GitOpsFormatTests.Job("Charge");
        job.ConcurrencyKey = "{{ input.customerId }}";
        job.MaxConcurrentRuns = 2;
        job.ConcurrencyGroup = "erp-db";
        job.RateLimits = [new RateLimitUse { Name = "stripe-api", Key = "{{ input.customerId }}", Units = 3 }];

        var snapshot = GitOpsFormat.FromProject([job], [], []);
        var file = GitOpsFormat.ToFiles(snapshot).Single(f => f.Path.StartsWith("jobs/"));
        var spec = (GitJobSpec)GitOpsFormat.Read([file]).Items[$"job:{job.Id}"].Spec;

        spec.ConcurrencyKey.Should().Be("{{ input.customerId }}");
        spec.MaxConcurrentRuns.Should().Be(2);
        spec.ConcurrencyGroup.Should().Be("erp-db");
        spec.RateLimits.Should().ContainSingle().Which.Units.Should().Be(3);
    }

    [Fact]
    public void Job_WithoutLimits_ShouldKeepItsFileAsBefore()
    {
        var job = GitOpsFormatTests.Job("Plain");

        var file = GitOpsFormat.ToFiles(GitOpsFormat.FromProject([job], [], [])).Single(f => f.Path.StartsWith("jobs/"));
        var json = JsonNode.Parse(file.Content)!.AsObject();

        json.ContainsKey("rateLimits").Should().BeFalse();
        json.ContainsKey("concurrencyKey").Should().BeFalse();
        json.ContainsKey("concurrencyGroup").Should().BeFalse();
    }

    [Fact]
    public void Workflow_ShouldCarryItsConcurrencyKeyAndGroup()
    {
        var workflow = GitOpsFormatTests.Flow("ETL", Guid.NewGuid());
        workflow.ConcurrencyKey = "{{ input.tenant }}";
        workflow.ConcurrencyGroup = "erp-db";

        var spec = GitOpsFormat.ToSpec(workflow);

        spec.ConcurrencyKey.Should().Be("{{ input.tenant }}");
        spec.ConcurrencyGroup.Should().Be("erp-db");
    }

    [Fact]
    public void Read_ShouldRefuseALimitWithoutAName()
    {
        var read = GitOpsFormat.Read([new GitOpsFile("rate-limits/x.json", """{"limit":5}""")]);

        read.Items.Should().BeEmpty();
        read.Errors.Should().ContainSingle().Which.Should().Contain("needs a name");
    }
}
