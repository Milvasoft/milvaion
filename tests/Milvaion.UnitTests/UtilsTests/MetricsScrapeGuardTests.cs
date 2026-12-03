using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Milvaion.Api.Utils;
using System.Net;

namespace Milvaion.UnitTests.UtilsTests;

/// <summary>
/// MLV-API-05: the anonymous Prometheus endpoint answers only local and private callers that did not come through a proxy.
/// </summary>
[Trait("Utils Unit Tests", "Metrics scrape guard.")]
public class MetricsScrapeGuardTests
{
    private static HttpContext Request(string address, string forwardingHeader = null)
    {
        var context = new DefaultHttpContext();

        context.Connection.RemoteIpAddress = address is null ? null : IPAddress.Parse(address);

        if (forwardingHeader != null)
            context.Request.Headers[forwardingHeader] = "203.0.113.7";

        return context;
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("::1")]
    [InlineData("10.42.0.17")]
    [InlineData("172.18.0.5")]
    [InlineData("192.168.1.20")]
    [InlineData("::ffff:10.0.0.1")]
    public void Defaults_ShouldAllowLocalAndPrivateScrapers(string address)
        => MetricsScrapeGuard.IsAllowed(Request(address), MetricsScrapeGuard.ParseNetworks(null)).Should().BeTrue();

    [Theory]
    [InlineData("203.0.113.7")]
    [InlineData("2001:db8::1")]
    [InlineData(null)]
    public void Defaults_ShouldRefusePublicOrUnknownCallers(string address)
        => MetricsScrapeGuard.IsAllowed(Request(address), MetricsScrapeGuard.ParseNetworks(null)).Should().BeFalse();

    [Theory]
    [InlineData("X-Forwarded-For")]
    [InlineData("Forwarded")]
    [InlineData("X-Real-IP")]
    public void Defaults_ShouldRefuseRequestsThatCameThroughAProxy(string header)
        => MetricsScrapeGuard.IsAllowed(Request("10.0.0.5", header), MetricsScrapeGuard.ParseNetworks(null)).Should().BeFalse();

    [Fact]
    public void AllowingEveryone_ShouldRestoreTheOldBehaviour()
    {
        var everyone = MetricsScrapeGuard.ParseNetworks(["0.0.0.0/0", "::/0"]);

        MetricsScrapeGuard.IsAllowed(Request("203.0.113.7", "X-Forwarded-For"), everyone).Should().BeTrue();
        MetricsScrapeGuard.IsAllowed(Request("2001:db8::1"), everyone).Should().BeTrue();
    }

    [Fact]
    public void ParseNetworks_ShouldFailOnAnInvalidCidr()
        => FluentActions.Invoking(() => MetricsScrapeGuard.ParseNetworks(["nope"])).Should().Throw<InvalidOperationException>();
}
