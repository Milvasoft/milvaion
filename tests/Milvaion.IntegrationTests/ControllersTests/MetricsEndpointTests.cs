using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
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

    /// <summary>The test server has no remote address; this gives requests the one a scraper would have.</summary>
    private sealed class RemoteAddressFilter(IPAddress address) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = address;

                return nextMiddleware(context);
            });

            next(app);
        };
    }

    private HttpClient ClientFrom(string address)
        => _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<IStartupFilter>(new RemoteAddressFilter(IPAddress.Parse(address)))))
                   .CreateClient();

    [Fact]
    public async Task Scrape_FromAnAllowedNetwork_ShouldReturnPrometheusMetrics()
    {
        var client = ClientFrom("10.42.0.17");

        // Something to measure
        await client.GetAsync($"{GlobalConstant.RoutePrefix}/v1/healthcheck/live");

        var response = await client.GetAsync(_metricsPath);
        var body = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        body.Should().Contain("# TYPE").And.Contain("http_server_request_duration_seconds");
    }

    [Fact]
    public async Task Scrape_FromAPublicAddress_ShouldNotFindTheEndpoint()
    {
        var response = await ClientFrom("203.0.113.7").GetAsync(_metricsPath);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("# TYPE");
    }

    [Fact]
    public async Task Scrape_ThroughAProxy_ShouldNotFindTheEndpoint()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, _metricsPath);
        request.Headers.Add("X-Forwarded-For", "203.0.113.7");

        var response = await ClientFrom("10.42.0.17").SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
