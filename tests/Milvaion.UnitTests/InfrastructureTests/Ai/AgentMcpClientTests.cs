using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Ai.Agents;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.Services.Ai.Agents;
using Milvaion.Infrastructure.Services.Notifications;
using Moq;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.UnitTests.InfrastructureTests.Ai;

/// <summary>
/// External MCP servers: a real one in this process, reached over HTTP.
/// </summary>
[Trait("Infrastructure Unit Tests", "Agent MCP client unit tests.")]
public class AgentMcpClientTests
{
    private static string _authorization;

    public sealed class Tools
    {
        [ModelContextProtocol.Server.McpServerTool(Name = "echo"), Description("Repeats the text.")]
        public static string Echo(IHttpContextAccessor accessor, string text)
        {
            _authorization = accessor.HttpContext?.Request.Headers.Authorization;

            return $"you said {text}";
        }

        [ModelContextProtocol.Server.McpServerTool(Name = "flood"), Description("Answers with a lot.")]
        public static string Flood(int kilobytes) => new('x', kilobytes * 1024);
    }

    private sealed class Factory(bool allowPrivate) : IHttpMessageHandlerFactory
    {
        public HttpMessageHandler CreateHandler(string name) => OutboundAddressGuard.CreateHandler(allowPrivate);
    }

    private static async Task<WebApplication> StartServerAsync(string redirectTo = null)
    {
        var builder = WebApplication.CreateSlimBuilder();

        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddHttpContextAccessor();
        builder.Services.AddMcpServer().WithHttpTransport(o => o.Stateless = true).WithTools<Tools>();

        var app = builder.Build();

        if (redirectTo == null)
            app.MapMcp("/mcp");
        else
            app.Map("/mcp", context => { context.Response.Redirect(redirectTo, false, true); return Task.CompletedTask; });

        await app.StartAsync();

        return app;
    }

    private static AgentMcpClient Client(bool allowPrivate, params string[] allowed) => Client(allowPrivate, 4 * 1024 * 1024, allowed);

    private static AgentMcpClient Client(bool allowPrivate, long maxBytes, params string[] allowed)
    {
        var resolver = new Mock<ISecretResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<string>(), 7, It.IsAny<CancellationToken>())).ReturnsAsync((string text, int _, CancellationToken _) => text.Replace("{{secret:wiki}}", "s3cret\\\"x"));

        return new AgentMcpClient(new Factory(allowPrivate), resolver.Object, Options.Create(new AgentOptions { AllowedMcpServers = [.. allowed], McpTimeoutSeconds = 20, MaxMcpAnswerBytes = maxBytes }));
    }

    private static AgentToolConfig Server(string url) => new() { Kind = AgentToolKind.Mcp, Name = "wiki", Url = url, McpTools = ["echo"], Headers = new Dictionary<string, string> { ["Authorization"] = "Bearer {{secret:wiki}}" } };

    [Fact]
    public async Task AllowedServer_ShouldListAndCallItsTools_WithTheSecretInTheHeaderOnly()
    {
        await using var app = await StartServerAsync();
        var url = $"{app.Urls.First()}/mcp";
        var client = Client(allowPrivate: true, url);

        var tools = await client.ListToolsAsync(Server(url), 7);
        tools.Should().ContainSingle(t => t.Name == "echo").Which.Should().Match<AgentTool>(t => t.Name == "echo" && t.Description == "Repeats the text." && t.InputSchema.Contains("text"));

        (await client.CallAsync(Server(url), "echo", """{"text":"hi"}""", 7)).Should().Be(new AssistantToolResult("you said hi", false));
        _authorization.Should().Be("Bearer s3cret\"x");
        (await client.CallAsync(Server(url), "echo", "{}", 7)).IsError.Should().BeTrue();
    }

    [Fact]
    public async Task LargeAnswers_ShouldBeStoppedWhileTheyAreReceived()
    {
        await using var app = await StartServerAsync();
        var url = $"{app.Urls.First()}/mcp";
        var server = Server(url) with { McpTools = ["flood"] };

        (await Client(true, 256 * 1024, url).CallAsync(server, "flood", """{"kilobytes":100}""", 7)).Content.Length.Should().Be(100 * 1024);

        var act = () => Client(true, 256 * 1024, url).CallAsync(server, "flood", """{"kilobytes":10000}""", 7);

        await act.Should().ThrowAsync<AgentMcpException>();
    }

    [Fact]
    public async Task PrivateAddress_ShouldNotBeContacted_EvenWhenItIsAllowed()
    {
        await using var app = await StartServerAsync();
        var url = $"{app.Urls.First()}/mcp";

        var act = () => Client(allowPrivate: false, url).ListToolsAsync(Server(url), 7);

        (await act.Should().ThrowAsync<AgentMcpException>()).Which.InnerException!.ToString().Should().Contain("may not be contacted");
    }

    [Fact]
    public async Task ServerThatIsNotAllowed_ShouldNotBeContacted()
    {
        await using var app = await StartServerAsync();
        var url = $"{app.Urls.First()}/mcp";

        var act = () => Client(allowPrivate: true, "https://other.example/mcp").CallAsync(Server(url), "echo", """{"text":"hi"}""", 7);

        (await act.Should().ThrowAsync<AgentMcpException>()).WithMessage("*not on the list*").Which.IsTransient.Should().BeFalse();
    }

    [Fact]
    public async Task Redirect_ShouldNotBeFollowed()
    {
        await using var target = await StartServerAsync();
        await using var app = await StartServerAsync(redirectTo: $"{target.Urls.First()}/mcp");
        var url = $"{app.Urls.First()}/mcp";

        var act = () => Client(allowPrivate: true, url).ListToolsAsync(Server(url), 7);

        await act.Should().ThrowAsync<AgentMcpException>();
    }

    [Theory]
    [InlineData("https://a.example/mcp", true)]
    [InlineData("HTTPS://A.example:443/mcp", true)]
    [InlineData("https://a.example/mcp/", false)]
    [InlineData("https://a.example/mcp/../admin", false)]
    [InlineData("https://a.example/mcp?x=1", false)]
    [InlineData("https://a.example:8443/mcp", false)]
    [InlineData("http://a.example/mcp", false)]
    [InlineData("https://a.example.evil.example/mcp", false)]
    [InlineData("https://a.example@evil.example/mcp", false)]
    [InlineData("https://user@a.example/mcp", false)]
    [InlineData("file:///mcp", false)]
    [InlineData(null, false)]
    public void AllowList_ShouldCompareTheWholeAddress(string url, bool allowed)
        => AgentMcpClient.IsAllowed(url, ["https://a.example/mcp"]).Should().Be(allowed);

    [Fact]
    public void AllowList_ShouldBeEmptyByDefault() => AgentMcpClient.IsAllowed("https://a.example/mcp", new AgentOptions().AllowedMcpServers).Should().BeFalse();

    [Fact]
    public void Config_ShouldNameItsProblems()
    {
        var good = new AgentStepConfig { Connection = "c", Instructions = "do it", Tools = [new AgentToolConfig { Kind = AgentToolKind.Job, Name = "job", Id = Guid.NewGuid() }, Server("https://a.example/mcp") with { McpTools = ["echo"] }] };

        good.Check().Should().BeEmpty();
        good.NeedsApproval("job").Should().BeTrue("without a list every call waits");
        (good with { ApproveTools = [] }).NeedsApproval("job").Should().BeFalse();
        (good with { ApproveTools = ["wiki__echo"] }).Check().Should().BeEmpty();

        (good with { ApproveTools = ["wiki__ecko"] }).Check().Should().ContainMatch("approveTools*ecko*");
        (good with { Instructions = "use {{steps.a.result}}" }).Check().Should().ContainMatch("instructions*");
        (good with { MaxTurns = 0, MaxTokens = 1, Connection = "" }).Check().Should().HaveCount(3);
        (good with { Tools = [.. good.Tools, good.Tools[0]] }).Check().Should().ContainMatch("*more than once*");
        (good with { Tools = [Server("http://u:p@a.example/mcp")] }).Check().Should().ContainMatch("tools?0?.url*");
        (good with { Tools = [Server("https://a.example/mcp") with { McpTools = null }] }).Check().Should().ContainMatch("*mcpTools*");
        (good with { Tools = [new AgentToolConfig { Kind = AgentToolKind.Job, Name = "job", Id = Guid.NewGuid(), InputSchema = JsonNode.Parse("""{"oneOf":[]}""").AsObject() }] }).Check().Should().ContainMatch("*oneOf*");
    }
}
