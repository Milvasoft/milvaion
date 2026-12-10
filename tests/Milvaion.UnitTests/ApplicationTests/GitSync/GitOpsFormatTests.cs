using FluentAssertions;
using Milvaion.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain;
using Milvasoft.Milvaion.Sdk.Domain.Enums;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;
using Milvaion.Application.GitSync;
using Milvaion.Domain;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.ApplicationTests.GitSync;

public class GitOpsFormatTests
{
    internal static ScheduledJob Job(string name, Guid? id = null, string data = """{"a":1}""") => new()
    {
        Id = id ?? Guid.NewGuid(),
        DisplayName = name,
        WorkerId = "sample-worker",
        JobNameInWorker = "SampleJob",
        JobData = data,
        CronExpression = "0 * * * *",
        Tags = "nightly, reports",
        IsActive = true,
    };

    internal static Workflow Flow(string name, Guid jobId, Guid? id = null)
    {
        var step = Guid.NewGuid();

        return new Workflow
        {
            Id = id ?? Guid.NewGuid(),
            Name = name,
            Definition = new WorkflowDefinition
            {
                Steps = [new WorkflowStepDefinition { Id = step, Key = "run", StepName = "Run", NodeType = WorkflowNodeType.Task, JobId = jobId }],
            },
        };
    }

    internal static ExclusionCalendar Calendar(string name, Guid? id = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        Name = name,
        Dates = [new DateOnly(2026, 12, 31), new DateOnly(2026, 1, 1)],
        Weekdays = [6, 0],
    };

    [Fact]
    public void ToFiles_ShouldWriteOneFilePerItem_UnderItsFolder()
    {
        var job = Job("Nightly Report");
        var snapshot = GitOpsFormat.FromProject([job, new ScheduledJob { Id = Guid.NewGuid(), DisplayName = "ext", IsExternal = true }], [Flow("Daily ETL", job.Id)], [Calendar("Holidays TR")]);

        var files = GitOpsFormat.ToFiles(snapshot);

        files.Select(f => f.Path).Should().Equal("milvaion.json", "calendars/holidays-tr.json", "jobs/nightly-report.json", "workflows/daily-etl.json");
        files.Should().OnlyContain(f => f.Content.EndsWith('\n') && !f.Content.Contains('\r'));

        var jobFile = JsonNode.Parse(files.Single(f => f.Path.StartsWith("jobs/")).Content)!;

        jobFile["id"]!.GetValue<Guid>().Should().Be(job.Id);
        jobFile["jobData"]!["a"]!.GetValue<int>().Should().Be(1);
        jobFile["tags"]!.AsArray().Select(t => t!.GetValue<string>()).Should().Equal("nightly", "reports");
        jobFile["concurrencyPolicy"]!.GetValue<string>().Should().Be("Skip", "enums are written by name");
    }

    [Fact]
    public void SameName_ShouldGetDistinctFiles()
    {
        var snapshot = GitOpsFormat.FromProject([Job("Report"), Job("report")], [], []);

        snapshot.Items.Values.Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).Should().HaveCount(2);
    }

    [Fact]
    public void ReadBack_ShouldGiveTheSameHashes_WhateverTheFormatting()
    {
        var job = Job("Nightly");
        var project = GitOpsFormat.FromProject([job], [Flow("Flow", job.Id)], [Calendar("Cal")]);

        var read = GitOpsFormat.Read(GitOpsFormat.ToFiles(project).Select(f => f with { Content = f.Content.Replace("\n", "\r\n").Replace("  ", "    ") }));

        read.Errors.Should().BeEmpty();
        read.Items.Keys.Should().BeEquivalentTo(project.Items.Keys);
        read.Items.Values.Should().OnlyContain(i => i.Hash == project.Items[i.Key].Hash);
    }

    [Fact]
    public void Read_ShouldReportBadFiles_AndIgnoreOtherFiles()
    {
        var id = Guid.NewGuid();
        var read = GitOpsFormat.Read(
        [
            new("README.md", "# hi"),
            new("jobs/broken.json", "{ not json"),
            new("jobs/no-worker.json", """{"displayName": "x"}"""),
            new("jobs/a.json", $$"""{"id": "{{id}}", "workerId": "w", "jobName": "J"}"""),
            new("jobs/b.json", $$"""{"id": "{{id}}", "workerId": "w", "jobName": "J"}"""),
            new("workflows/no-id.json", """{"name": "Made by hand"}"""),
        ]);

        read.Items.Should().HaveCount(2);
        read.Items.Values.Single(i => i.Kind == GitItemKind.Workflow).Id.Should().Be(GitOpsFormat.IdFromPath("workflows/no-id.json"));
        read.Errors.Should().HaveCount(3);
        read.Errors.Should().Contain(e => e.StartsWith("jobs/b.json") && e.Contains("used by jobs/a.json"));
    }

    [Theory]
    [InlineData("Günlük Rapor!", "gunluk-rapor")]
    [InlineData("  ", "item")]
    [InlineData("A/B\\C", "a-b-c")]
    public void Slug_ShouldBeSafeForFileNames(string name, string expected)
        => GitOpsFormat.Slug(name).Should().Be(expected);

    [Theory]
    [InlineData("", "")]
    [InlineData("/milvaion/prod/", "milvaion/prod")]
    [InlineData("a\\b", "a/b")]
    public void NormalizeFolder_ShouldKeepPathsInsideTheRepository(string folder, string expected)
        => GitOpsWorkspace.NormalizeFolder(folder).Should().Be(expected);

    [Theory]
    [InlineData("../outside")]
    [InlineData("a/../../b")]
    [InlineData(".git/hooks")]
    [InlineData("a b")]
    public void NormalizeFolder_ShouldRefuseEscapes(string folder)
        => FluentActions.Invoking(() => GitOpsWorkspace.NormalizeFolder(folder)).Should().Throw<ArgumentException>();
}
