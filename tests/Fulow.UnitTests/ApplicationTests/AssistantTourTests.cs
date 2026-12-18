using FluentAssertions;
using Fulow.Application.Dtos.AiAssistantDtos;
using Fulow.Application.Features.Ai.Assistant;
using Xunit;

namespace Fulow.UnitTests.ApplicationTests;

[Trait("Application Unit Tests", "The guided tour's steps.")]
public class AssistantTourTests
{
    private static readonly HashSet<string> _ids = ["e1", "e2"];

    [Fact]
    public void Read_ShouldKeepATargetThatWasOnTheScreen()
    {
        var step = AssistantTour.Read("""{"target":"e2","text":"Click New workflow.","waitFor":"route","done":false}""", _ids);

        step.Target.Should().Be("e2");
        step.WaitFor.Should().Be("route");
        step.InventedTarget.Should().BeFalse();
    }

    [Fact]
    public void Read_ShouldDropAnInventedTarget()
    {
        var step = AssistantTour.Read("""Sure: {"target":"e99","text":"Click it.","waitFor":"click"}""", _ids);

        step.Target.Should().BeNull();
        step.WaitFor.Should().Be("none");
        step.InventedTarget.Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("no json")]
    [InlineData("""{"target":"e1"}""")]
    [InlineData("""{"target":"e1","text":""")]
    public void Read_ShouldRefuseWhatCannotBeUsed(string answer) => AssistantTour.Read(answer, _ids).Should().BeNull();

    [Fact]
    public void Read_DoneShouldPointNowhere()
    {
        var step = AssistantTour.Read("""{"target":"e1","text":"Saved, well done.","waitFor":"click","done":true}""", _ids);

        step.Done.Should().BeTrue();
        step.Target.Should().BeNull();
    }

    [Fact]
    public void Input_ShouldHoldTheGoalScreenStepsAndData()
    {
        var request = new AssistantTourNextRequest
        {
            Goal = "how do I create a workflow?",
            Screen = new() { Route = "/workflows", Title = "The \"Workflows\" page" },
            Steps = [new() { Target = "Workflows", Text = "Open Workflows.", Outcome = "done" }]
        };

        var elements = AssistantTour.Elements([new() { Id = "e1", Role = "link", Label = "New workflow", Tour = "workflows.new" }, new() { Id = "toolongid123", Label = "x" }]);
        var input = AssistantTour.Input(request, elements, "app connections (name: app): order-api: http");

        elements.Should().ContainSingle().Which.Should().Be("e1 | link | New workflow | tour=workflows.new");
        input.Should().Contain("<goal>how do I create a workflow?</goal>").And.Contain("<screen route=\"/workflows\" title=\"The 'Workflows' page\">").And.Contain("1. Open Workflows. [target: Workflows; user: done]").And.Contain("order-api");
    }

    [Fact]
    public void Input_ShouldListWhatStillStopsSaving()
    {
        var request = new AssistantTourNextRequest { Goal = "create a workflow", Screen = new() { Route = "/workflows/new/builder", Unmet = ["Workflow name is required.", " "] } };

        var input = AssistantTour.Input(request, [], "");

        input.Should().Contain("<unmet>\n- Workflow name is required.\n</unmet>".ReplaceLineEndings());
    }

    [Fact]
    public void Instructions_ShouldHoldKlavozsRulesAndTheMapOfTheDashboard()
        => AssistantTour.Instructions.Should().StartWith(AssistantTour.Marker)
                                              .And.Contain("BLOCKING dialog")
                                              .And.Contain("<app name=\"Fulow\">")
                                              .And.Contain("<places>")
                                              .And.Contain("settings.secrets | Secrets");

    [Fact]
    public void InstructionsFor_ShouldShortenTheMapForASmallContextWindow()
    {
        var shorter = AssistantTour.InstructionsFor("How do I add a calendar?", 8_000);

        shorter.Length.Should().BeLessThan(AssistantTour.Instructions.Length / 2);
        shorter.Should().StartWith(AssistantTour.Marker)
               .And.Contain("\nnav.calendars | Calendars")
               .And.Contain("\ncalendars.new | Create Calendar")
               .And.NotContain("\ngit-sync.disconnect |")
               .And.Contain("</places>");
        AssistantTour.InstructionsFor("How do I add a calendar?", 200_000).Should().Be(AssistantTour.Instructions);
    }

    [Fact]
    public void Read_ShouldFindTheStepAfterASentenceWithBraces()
        => AssistantTour.Read("""Use {curly} first. {"target":"e1","text":"Click it.","waitFor":"click","done":false}""", _ids).Target.Should().Be("e1");
}
