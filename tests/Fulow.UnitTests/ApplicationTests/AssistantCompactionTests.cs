using FluentAssertions;
using Fulow.Application.Features.Ai.Assistant;
using Fulow.Domain.Enums;
using Xunit;

namespace Fulow.UnitTests.ApplicationTests;

[Trait("Application Unit Tests", "Summarizing long conversations of the assistant.")]
public class AssistantCompactionTests
{
    private static AssistantCompaction.Message User(int sequence, string text = "q") => new(sequence, AiConversationRole.User, text, []);
    private static AssistantCompaction.Message Model(int sequence, string text = "a", params AssistantCompaction.Call[] calls) => new(sequence, AiConversationRole.Assistant, text, calls);
    private static AssistantCompaction.Message Tool(int sequence) => new(sequence, AiConversationRole.Tool, null, []);

    [Fact]
    public void Cutoff_ShouldKeepTheNewestTurnsWithEverythingAfterThem()
    {
        List<AssistantCompaction.Message> messages = [User(1), Model(2), Tool(3), Model(4), User(5), Model(6), User(7), Model(8)];

        AssistantCompaction.Cutoff(messages, 2).Should().Be(4, "the turn of message 5 and all after it stay");
    }

    [Fact]
    public void Cutoff_ShouldBeNull_WhenThereAreNoMoreTurnsThanKept()
    {
        List<AssistantCompaction.Message> messages = [User(1), Model(2), Tool(3), Model(4), User(5), Model(6)];

        AssistantCompaction.Cutoff(messages, 2).Should().BeNull();
        AssistantCompaction.Cutoff(messages, 4).Should().BeNull();
    }

    [Fact]
    public void Cutoff_ShouldKeepAtLeastTheLatestTurn()
    {
        List<AssistantCompaction.Message> messages = [User(1), Model(2), User(3), Model(4), Tool(5)];

        AssistantCompaction.Cutoff(messages, 0).Should().Be(2, "a turn in progress is never cut");
    }

    [Fact]
    public void Transcript_ShouldHoldTheSummarySoFarAndTheCalls()
    {
        var transcript = AssistantCompaction.Transcript("Job 12 fails nightly.", [User(1, "why does it fail?"), Model(2, "Looking.", new AssistantCompaction.Call("get_job", """{"id":12}""", "timeout after 30s"))]);

        transcript.Should().StartWith("<summary-so-far>\nJob 12 fails nightly.\n</summary-so-far>")
                  .And.Contain("USER: why does it fail?")
                  .And.Contain("""[called get_job {"id":12}]""")
                  .And.Contain("[get_job answered: timeout after 30s]");
    }

    [Fact]
    public void Transcript_ShouldCutLongResults()
    {
        var result = new string('x', AssistantCompaction.MaxResultLength + 100);

        var transcript = AssistantCompaction.Transcript(null, [Model(1, "a", new AssistantCompaction.Call("list_jobs", "{}", result))]);

        transcript.Should().Contain("100 more characters").And.NotContain(result);
    }

    [Fact]
    public void Transcript_ShouldDropTheOldestMessagesFirst_WhenTooLong()
    {
        var big = new string('y', AssistantCompaction.MaxTranscriptLength / 2);

        var transcript = AssistantCompaction.Transcript("kept", [User(1, "first " + big), User(2, "second " + big), User(3, "third")]);

        transcript.Should().Contain("kept").And.Contain("third").And.NotContain("first ");
        transcript.Length.Should().BeLessThanOrEqualTo(AssistantCompaction.MaxTranscriptLength);
    }

    [Fact]
    public void Prefix_ShouldWrapTheSummary()
        => AssistantCompaction.Prefix(" notes ").Should().Be("<earlier-conversation-summary>\nnotes\n</earlier-conversation-summary>\n\n");
}
