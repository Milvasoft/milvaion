using FluentAssertions;
using Milvaion.Application.Utils;
using Milvaion.Application.Utils.Constants;
using Milvaion.IntegrationTests.TestBase;
using System.Net;
using System.Net.Http.Json;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Integration tests for VersionController.")]
public class VersionControllerTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    [Theory]
    [InlineData($"{GlobalConstant.RoutePrefix}/v1.0/version")]
    [InlineData($"{GlobalConstant.RoutePrefix}/v1/version")]
    public async Task GetVersion_WithoutAuthorization_ShouldReturnTheRunningVersion(string url)
    {
        // Act
        var response = await _factory.CreateClient().GetAsync(url);

        // Assert
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/json", "a deploy check must get the version, not the dashboard's index.html");

        var body = await response.Content.ReadFromJsonAsync<VersionBody>();
        body.Version.Should().Be(MilvaionVersion.Current).And.MatchRegex(@"^\d+\.\d+\.\d+");
    }

    private sealed record VersionBody(string Version);
}
