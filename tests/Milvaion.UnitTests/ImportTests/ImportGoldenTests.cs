using FluentAssertions;
using Milvaion.Application.Importing;
using System.Text.RegularExpressions;

namespace Milvaion.UnitTests.ImportTests;

/// <summary>
/// The plan of one realistic export per source, compared with its golden file. Run with UPDATE_GOLDEN=1 to rewrite the
/// golden files after an intended change, and review the diff.
/// </summary>
[Trait("Application Unit Tests", "Import plans of the fixture exports.")]
public partial class ImportGoldenTests
{
    /// <summary>
    /// Literal credentials in the fixtures. None of them may appear in a plan, a report or a generated file.
    /// </summary>
    private static readonly string[] _fixtureSecrets =
    [
        "example-not-a-real-key-123",
        "example-header-key-456",
        "example-db-password",
        "XXXXXXXXXXXXXXXX",
        "example-webhook-key-not-real",
        "example-backup-password",
        "example-report-pass",
        "example-summary-token",
        "example-inline-token",
        "example-partner-pass",
        "example-smtp-password",
        "example-temporal-key-0001",
    ];

    public static TheoryData<ImportSource, string> Sources => new()
    {
        { ImportSource.N8n, "n8n" },
        { ImportSource.Kestra, "kestra" },
        { ImportSource.Crontab, "crontab" },
        { ImportSource.Kubernetes, "kubernetes" },
        { ImportSource.Hangfire, "hangfire" },
        { ImportSource.Quartz, "quartz" },
        { ImportSource.Temporal, "temporal" },
    };

    [Theory]
    [MemberData(nameof(Sources))]
    public void Plan_OfTheFixture_MatchesItsGoldenFile(ImportSource source, string folder)
    {
        var plan = ImportFixtures.Plan(source, folder);
        var json = ImportPlanner.Normalize(ImportPlanner.ToJson(plan)).ReplaceLineEndings("\n");

        if (Environment.GetEnvironmentVariable("UPDATE_GOLDEN") == "1")
        {
            File.WriteAllText(ImportFixtures.GoldenSourcePath(folder), json);
            return;
        }

        var path = ImportFixtures.GoldenSourcePath(folder) is { } inSource && File.Exists(inSource) ? inSource : ImportFixtures.GoldenOutputPath(folder);
        var golden = File.ReadAllText(path).ReplaceLineEndings("\n");

        json.Should().Be(golden, $"the plan of the {folder} fixture changed; rerun with UPDATE_GOLDEN=1 if that is intended");
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public void Plan_NeverHoldsTheCredentialsOfTheSource(ImportSource source, string folder)
    {
        var plan = ImportFixtures.Plan(source, folder);
        var everything = ImportPlanner.ToJson(plan) + string.Concat(plan.Files.Select(f => f.Content));

        foreach (var secret in _fixtureSecrets)
            everything.Should().NotContain(secret);
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public void Plan_OfTheFixture_HasConvertedOrFlaggedItemsWithWorkflowsTheApiAccepts(ImportSource source, string folder)
    {
        var plan = ImportFixtures.Plan(source, folder);

        plan.Items.Should().NotBeEmpty();
        plan.Items.Where(i => i.Status != ImportItemStatus.Unsupported).Should().NotBeEmpty();

        foreach (var item in plan.Items)
        {
            if (item.Status == ImportItemStatus.Unsupported)
            {
                item.Notes.Should().Contain(n => n.Level == ImportNoteLevel.Unsupported, $"{item.Key} must say why it is not imported");
                continue;
            }

            if (item.Status == ImportItemStatus.NeedsAttention)
            {
                (item.Notes.Any(n => n.Level != ImportNoteLevel.Info) || item.Workflow != null && ImportWorkflows.NeedsAttention(item.Workflow)).Should().BeTrue($"{item.Key} must say what to finish");
                (item.Job?.IsActive ?? item.Workflow.IsActive).Should().BeFalse($"{item.Key} needs attention, so it is created disabled");
            }

            if (item.Job != null)
            {
                item.Job.JobName.Should().NotBeNullOrWhiteSpace();
                item.Job.WorkerId.Should().NotBeNullOrWhiteSpace();

                if (item.Job.Cron != null)
                    CronConversion.Validate(item.Job.Cron).Should().BeNull();
            }

            if (item.Workflow != null)
            {
                foreach (var workflow in ImportWorkflows.ChildrenFirst(item.Workflow))
                    ImportWorkflows.Validate(workflow).Should().BeEmpty($"{workflow.Name} must save as it is");
            }
        }
    }

    [Fact]
    public void GoldenFiles_HoldNoSecretValues()
    {
        foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "ImportTests", "Golden")))
        {
            var text = File.ReadAllText(file);

            foreach (var secret in _fixtureSecrets)
                text.Should().NotContain(secret, $"{Path.GetFileName(file)} must not hold a credential");

            SecretReference().Matches(text).Should().NotBeEmpty($"{Path.GetFileName(file)} should refer to secrets by name");
        }
    }

    [GeneratedRegex(@"\{\{secret:[a-z0-9][a-z0-9._-]*\}\}")]
    private static partial Regex SecretReference();
}
