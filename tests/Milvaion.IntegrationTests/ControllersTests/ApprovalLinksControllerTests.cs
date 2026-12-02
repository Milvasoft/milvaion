using FluentAssertions;
using Milvaion.Application.Utils.Constants;
using Milvaion.IntegrationTests.TestBase;
using System.Net.Http.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for ApprovalLinksController.")]
public class ApprovalLinksControllerTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _baseUrl = $"{GlobalConstant.RoutePrefix}/v1.0/approvallinks";

    [Theory]
    [InlineData("view")]
    [InlineData("respond")]
    public async Task Get_ShouldNeverReachTheApproval(string path)
    {
        var response = await _factory.CreateClient().GetAsync($"{_baseUrl}/{path}?token=x&approved=true");

        // Refused, or answered with the dashboard page by the SPA fallback; never by the endpoint.
        (await response.Content.ReadAsStringAsync()).Should().NotContain("isSuccess");
    }

    [Fact]
    public async Task InvalidToken_ShouldBeRefusedWithoutASignIn()
    {
        var client = _factory.CreateClient();

        var view = await client.PostAsJsonAsync($"{_baseUrl}/view", new { token = "x.y" });
        var respond = await client.PostAsJsonAsync($"{_baseUrl}/respond", new { token = "x.y", approved = true });

        (await view.Content.ReadAsStringAsync()).Should().Contain("\"isSuccess\":false");
        (await respond.Content.ReadAsStringAsync()).Should().Contain("\"isSuccess\":false");
    }
}
