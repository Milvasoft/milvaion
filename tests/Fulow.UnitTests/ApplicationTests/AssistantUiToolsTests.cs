using FluentAssertions;
using Fulow.Application.Features.Ai.Assistant;
using Xunit;

namespace Fulow.UnitTests.ApplicationTests;

[Trait("Application Unit Tests", "Pages the assistant may open in the browser.")]
public class AssistantUiToolsTests
{
    [Theory]
    [InlineData("/jobs/0193", "/jobs/0193")]
    [InlineData(" /workflows/1/builder ", "/workflows/1/builder")]
    [InlineData("/failed-executions?jobId=12&page=2", "/failed-executions?jobId=12&page=2")]
    [InlineData("https://evil.example/x", null)]
    [InlineData("//evil.example/x", null)]
    [InlineData("/\\evil.example", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("/jobs/../../etc", null)]
    [InlineData("/jobs/<script>", null)]
    [InlineData("/jobs#x", null)]
    [InlineData("", null)]
    public void CleanPath_ShouldLetOnlyPagesOfTheInterfacePass(string path, string expected)
        => AssistantUiTools.CleanPath(path).Should().Be(expected);

    [Fact]
    public void ReadPath_ShouldReadTheArgument()
    {
        AssistantUiTools.ReadPath("""{"path":"/workers"}""").Should().Be("/workers");
        AssistantUiTools.ReadPath("""{"path":1}""").Should().BeNull();
        AssistantUiTools.ReadPath("nonsense").Should().BeNull();
    }

    [Fact]
    public void ReadResult_ShouldTakeOnlyReadOnlySourceTools()
    {
        var (result, error) = AssistantUiTools.ReadResult("""{"kind":"chart","title":"Failures","tool":"get_job_statistics","arguments":{"days":7},"path":"days","chartType":"line","xField":"day","yFields":["failed"]}""");

        error.Should().BeNull();
        result.Should().BeEquivalentTo(new AssistantUiTools.Result("chart", "Failures", "get_job_statistics", """{"days":7}""", "days", "day", ["failed"], "line"));

        AssistantUiTools.ReadResult("""{"kind":"table","tool":"delete_job"}""").Error.Should().Contain("tool is one of");
        AssistantUiTools.ReadResult("""{"kind":"map","tool":"list_jobs"}""").Error.Should().Contain("kind");
        AssistantUiTools.ReadResult("""{"kind":"table","tool":"list_jobs"}""").Result.Title.Should().Be("list_jobs");
    }
}
