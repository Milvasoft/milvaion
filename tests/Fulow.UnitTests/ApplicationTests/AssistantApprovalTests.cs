using FluentAssertions;
using Fulow.Application.Features.Ai.Assistant;
using Fulow.Application.Interfaces.Ai;
using Xunit;

namespace Fulow.UnitTests.ApplicationTests;

[Trait("Application Unit Tests", "Which changes wait for the user.")]
public class AssistantApprovalTests
{
    private static readonly AssistantTool _read = new("list_jobs", "", "{}", IsReadOnly: true);
    private static readonly AssistantTool _change = new("set_job_active", "", "{}", IsReadOnly: false);
    private static readonly AssistantTool _delete = new("delete_job", "", "{}", IsReadOnly: false, IsDestructive: true);

    [Theory]
    [InlineData(null, false, true, true)]
    [InlineData("ask", false, true, true)]
    [InlineData("whatever", false, true, true)]
    [InlineData("auto", false, false, true)]
    [InlineData(" Auto", false, false, true)]
    [InlineData("all", false, false, false)]
    public void Asks_ShouldFollowTheMode(string mode, bool read, bool change, bool delete)
    {
        AssistantApproval.Asks(mode, _read).Should().Be(read);
        AssistantApproval.Asks(mode, _change).Should().Be(change);
        AssistantApproval.Asks(mode, _delete).Should().Be(delete);
    }
}
