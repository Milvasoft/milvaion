using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Milvaion.Application.Utils.Constants;
using Milvaion.IntegrationTests.TestBase;
using System.Net;
using Xunit.Abstractions;

namespace Milvaion.IntegrationTests.ControllersTests;

/// <summary>
/// The Prometheus scraping endpoint: real metrics for an allowed scraper (it used to answer 200 with an empty body), and
/// nothing for a caller from outside the allowed networks (MLV-API-05).
/// </summary>
[Collection(nameof(MilvaionTestCollection))]
[Trait("Controller Integration Tests", "Prometheus scraping endpoint.")]
public class MetricsEndpointTests(CustomWebApplicationFactory factory, ITestOutputHelper output) : IntegrationTestBase(factory, output)
{
    private const string _metricsPath = "/api/metrics";

    /// <summary>
    /// Sends a request through the shared test server with the remote address a scraper would have. TestServer leaves the
    /// address empty, and a second host (WithWebHostBuilder) would start its own background services next to the shared one.
    /// </summary>
    private async Task<(int Status, string Body)> ScrapeAsync(string address, string forwardedFor = null)
    {
        var context = await _factory.Server.SendAsync(c =>
        {
            c.Request.Method = HttpMethods.Get;
            c.Request.Path = _metricsPath;
            c.Connection.RemoteIpAddress = IPAddress.Parse(address);

            if (forwardedFor != null)
                c.Request.Headers["X-Forwarded-For"] = forwardedFor;
        });

        using var reader = new StreamReader(context.Response.Body);

        return (context.Response.StatusCode, await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task Scrape_FromAnAllowedNetwork_ShouldReturnPrometheusMetrics()
    {
        // Something to measure
        await _factory.CreateClient().GetAsync($"{GlobalConstant.RoutePrefix}/v1/healthcheck/live");

        var (status, body) = await ScrapeAsync("10.42.0.17");

        status.Should().Be(StatusCodes.Status200OK);
        body.Should().Contain("# TYPE").And.Contain("http_server_request_duration_seconds");
    }

    [Fact]
    public async Task Scrape_FromAPublicAddress_ShouldNotFindTheEndpoint()
    {
        var (status, body) = await ScrapeAsync("203.0.113.7");

        status.Should().Be(StatusCodes.Status404NotFound);
        body.Should().NotContain("# TYPE");
    }

    [Fact]
    public async Task Scrape_ThroughAProxy_ShouldNotFindTheEndpoint()
    {
        var (status, _) = await ScrapeAsync("10.42.0.17", forwardedFor: "203.0.113.7");

        status.Should().Be(StatusCodes.Status404NotFound);
    }
}
