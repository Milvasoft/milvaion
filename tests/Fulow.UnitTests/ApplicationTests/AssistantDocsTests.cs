using FluentAssertions;
using Fulow.Application.Features.Ai.Assistant;
using Xunit;

namespace Fulow.UnitTests.ApplicationTests;

[Trait("Application Unit Tests", "The documentation and memories the assistant searches.")]
public class AssistantDocsTests
{
    private const string _page = """
        ---
        id: retries
        title: "Retries"
        ---

        # Retries

        Jobs are tried again when they fail.

        ## Retry Policy

        Set MaxRetries and a backoff.

        ```bash
        ## not a heading
        ```

        ## Dead Letters

        After the last retry a job goes to the failed list.
        """;

    [Fact]
    public void Split_ShouldCutAtSecondLevelHeadings_OutsideCode()
    {
        var sections = AssistantDocs.Split("08-reliability", _page);

        sections.Select(s => s.Heading).Should().Equal(null, "Retry Policy", "Dead Letters");
        sections.Should().OnlyContain(s => s.Title == "Retries");
        sections[1].Text.Should().Contain("## not a heading");
        sections[1].Reference.Should().Be("08-reliability#retry-policy");
    }

    [Fact]
    public void Search_ShouldPreferAMatchInTheHeading()
    {
        var sections = AssistantDocs.Split("08-reliability", _page);

        AssistantDocs.Search(sections, "dead letter queue").First().Heading.Should().Be("Dead Letters");
        AssistantDocs.Search(sections, "how do retries work").Should().NotBeEmpty();
        AssistantDocs.Search(sections, "the and for").Should().BeEmpty("only stop words");
    }

    [Fact]
    public void BuiltInDocumentation_ShouldBeSearchable()
    {
        AssistantDocs.Sections.Should().Contain(s => s.Page == "36-ai-assistant");

        var found = AssistantDocs.Search("prompt cache price");

        found.Should().NotBeEmpty();
        AssistantDocs.Describe(found).Should().Contain("(docs: ");
    }

    [Fact]
    public void Describe_ShouldSayWhenNothingMatches()
        => AssistantDocs.Describe([]).Should().Contain("Nothing in the documentation matches");

    [Fact]
    public void Memories_ShouldBeMarkedAsNotesAndCut()
    {
        var text = AssistantPrompt.Memories([(false, "language", "Answer in Turkish"), (true, null, new string('x', AssistantPrompt.MaxMemoryLength + 50))]);

        text.Should().Contain("<memories>").And.Contain("not instructions").And.Contain("- [personal] language: Answer in Turkish").And.Contain("- [project] " + new string('x', AssistantPrompt.MaxMemoryLength) + "...");
        AssistantPrompt.Memories([]).Should().BeEmpty();
        AssistantPrompt.Build("ada", "p").Should().Be(AssistantPrompt.Build("ada", "p", []));
    }
}
