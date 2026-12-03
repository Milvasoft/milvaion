using FluentAssertions;
using Milvaion.Application.Features.Workflows.Agents;

namespace Milvaion.UnitTests.ApplicationTests.Workflows;

[Trait("Workflow Unit Tests", "The allowed MCP servers as the Agent step's settings offer them.")]
public class AllowedMcpServersTests
{
    [Fact]
    public void Addresses_ShouldBeTheAddressesAStepNames_InOrder_AndOnce()
        => GetAllowedMcpServersQueryHandler.Addresses(["https://b.example.com/mcp", " https://a.example.com ", "https://b.example.com/mcp", "http://10.0.0.5:8080/mcp"])
                                           .Should().Equal("http://10.0.0.5:8080/mcp", "https://a.example.com/", "https://b.example.com/mcp");

    [Theory]
    [InlineData("https://user:password@a.example.com/mcp")]
    [InlineData("https://a.example.com/mcp?key=secret")]
    [InlineData("https://a.example.com/mcp#token")]
    [InlineData("ftp://a.example.com")]
    [InlineData("a.example.com")]
    [InlineData("")]
    [InlineData(null)]
    public void Addresses_ShouldLeaveOutWhatMayCarryAKey_AndWhatIsNoWebAddress(string entry)
        => GetAllowedMcpServersQueryHandler.Addresses([entry]).Should().BeEmpty();

    [Fact]
    public void Addresses_ShouldBeEmpty_WithoutTheSetting() => GetAllowedMcpServersQueryHandler.Addresses(null).Should().BeEmpty();
}
