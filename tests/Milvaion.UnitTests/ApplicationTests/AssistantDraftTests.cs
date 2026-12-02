using FluentAssertions;
using Milvaion.Application.Features.Ai.Assistant;

namespace Milvaion.UnitTests.ApplicationTests;

[Trait("Application Unit Tests", "Assistant: drafts of jobs and workflows as a diff.")]
public class AssistantDraftTests
{
    [Fact]
    public void Update_ShouldShowOnlyWhatChanges()
    {
        var changes = AssistantDraft.Build("update_job",
                                           """{"jobId":"1","displayName":"New","cronExpression":"0 0 9 * * *","tags":null,"jobData":"{\"a\":2}"}""",
                                           """{"id":"1","displayName":"Old","cronExpression":"0 0 9 * * *","tags":"x","jobData":"{\"a\":1}"}""");

        changes.Select(c => c.Field).Should().Equal("displayName", "jobData");
        changes[0].Should().Match<Milvaion.Application.Dtos.AiAssistantDtos.AssistantChangeDto>(c => c.Before == "Old" && c.After == "New");
        changes[1].Before.Should().Contain("\"a\": 1");
        changes[1].After.Should().Contain("\"a\": 2");
    }

    [Fact]
    public void Create_ShouldShowEverything()
    {
        var changes = AssistantDraft.Build("create_job", """{"displayName":"New","isActive":false}""", null);

        changes.Should().HaveCount(2).And.OnlyContain(c => c.Before == null);
        changes[1].After.Should().Be("false");
    }

    [Fact]
    public void WorkflowSteps_ShouldShowWhatANewDefinitionDrops()
    {
        const string current = """{"steps":[{"id":"s1","key":"fetch","stepName":"Fetch","nodeType":"Task","jobId":"j1","jobDisplayName":"Fetch job","workerId":"w","policy":{"maxAttempts":3},"delaySeconds":0,"positionX":10}],"edges":[]}""";

        var same = AssistantDraft.Build("update_workflow", """{"workflowId":"1","steps":[{"tempId":"s1","nodeType":"Task","key":"fetch","stepName":"Fetch","jobId":"j1","policy":{"maxAttempts":3}}],"edges":[]}""", current);
        same.Should().BeEmpty("the order of fields and where a step is drawn do not matter");

        var dropped = AssistantDraft.Build("update_workflow", """{"workflowId":"1","steps":[{"tempId":"s1","key":"fetch","stepName":"Fetch","nodeType":"Task","jobId":"j1"}],"edges":[]}""", current);
        dropped.Should().ContainSingle().Which.Before.Should().Contain("maxAttempts");
        dropped[0].After.Should().NotContain("maxAttempts");
    }

    [Fact]
    public void UnknownFieldsOfACall_ShouldBeShown()
        => AssistantDraft.Build("create_workflow", """{"steps":[{"tempId":"a","surprise":"x"}]}""", null).Single().After.Should().Contain("surprise");

    [Theory]
    [InlineData("create_job", true)]
    [InlineData("update_workflow", true)]
    [InlineData("delete_job", false)]
    [InlineData("trigger_job", false)]
    public void IsDraft_ShouldCoverJobsAndWorkflows(string tool, bool expected) => AssistantDraft.IsDraft(tool).Should().Be(expected);
}
