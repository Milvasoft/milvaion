using System.Net;

namespace Milvaion.Api.Utils;

/// <summary>
/// Decides who may read the Prometheus scraping endpoint. It is anonymous (Prometheus scrapes without credentials), so it
/// answers only callers from <c>MilvaionConfig:OpenTelemetry:ScrapeAllowedNetworks</c> that did not come through a proxy.
/// </summary>
/// <remarks>
/// The default networks are loopback and the private ranges, where an in-cluster or same-host Prometheus scrapes from.
/// A request that came through a reverse proxy or ingress carries a forwarding header and is refused, because the proxy's
/// own private address says nothing about the caller. Set the networks to <c>0.0.0.0/0</c> and <c>::/0</c> to allow
/// everyone, as earlier versions did.
/// </remarks>
public static class MetricsScrapeGuard
{
    /// <summary>
    /// Networks allowed when the configuration names none.
    /// </summary>
    public static readonly string[] DefaultAllowedNetworks = ["127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"];

    private static readonly string[] _forwardingHeaders = ["X-Forwarded-For", "Forwarded", "X-Real-IP"];

    /// <summary>
    /// Parses the configured networks, or the defaults when none is configured. Throws on an invalid CIDR.
    /// </summary>
    public static IPNetwork[] ParseNetworks(IEnumerable<string> configured)
    {
        var networks = configured?.Where(n => !string.IsNullOrWhiteSpace(n)).ToArray();

        return [.. (networks is { Length: > 0 } ? networks : DefaultAllowedNetworks).Select(n => IPNetwork.TryParse(n.Trim(), out var network)
            ? network
            : throw new InvalidOperationException($"MilvaionConfig:OpenTelemetry:ScrapeAllowedNetworks contains an invalid CIDR: '{n}'"))];
    }

    /// <summary>
    /// True when the caller may read the metrics.
    /// </summary>
    public static bool IsAllowed(HttpContext context, IReadOnlyCollection<IPNetwork> networks)
    {
        var allowsEveryone = networks.Any(n => n.PrefixLength == 0);

        if (!allowsEveryone && _forwardingHeaders.Any(h => context.Request.Headers.ContainsKey(h)))
            return false;

        var address = context.Connection.RemoteIpAddress;

        if (address is null)
            return allowsEveryone;

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        return networks.Any(n => n.BaseAddress.AddressFamily == address.AddressFamily && n.Contains(address));
    }
}
