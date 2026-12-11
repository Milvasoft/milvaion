using FluentAssertions;
using Milvaion.Application.Features.Workflows.GetWorkflowDetail;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

public class StepServicesTests
{
    private static readonly Dictionary<string, string> _connections = new(StringComparer.OrdinalIgnoreCase) { ["team-slack"] = "slack" };

    [Theory]
    [InlineData("""{"configName":"gmail"}""", "gmail")]
    [InlineData("""{"ConfigName":"Google-Workspace"}""", "gmail")]
    [InlineData("""{"configName":"outlook-sales"}""", "outlook")]
    [InlineData("""{"configName":"default"}""", "email")]
    [InlineData("not json", "email")]
    [InlineData(null, "email")]
    public void AnEmailJob_IsNamedByItsSmtpConfiguration(string jobData, string expected)
        => StepServices.Of("SendEmailJob", jobData, null).Should().Be(expected);

    [Fact]
    public void AConnectorJob_IsItsConnectionsConnector()
        => StepServices.Of("HttpRequestSenderJob", """{"connector":{"connection":"team-slack","action":"post-message"},"input":{}}""", _connections).Should().Be("slack");

    [Theory]
    [InlineData("""{"connector":{"connection":"gone","action":"x"}}""")]
    [InlineData("""{"url":"https://example.com"}""")]
    [InlineData("""{"connector": 5}""")]
    public void AJobWithNoKnownConnection_HasNoService(string jobData)
        => StepServices.Of("HttpRequestSenderJob", jobData, _connections).Should().BeNull();
}
