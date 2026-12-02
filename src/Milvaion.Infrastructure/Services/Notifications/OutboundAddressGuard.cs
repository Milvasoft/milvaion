using System.Net;
using System.Net.Sockets;

namespace Milvaion.Infrastructure.Services.Notifications;

/// <summary>
/// Decides which addresses a request that a user configured may go to. The check is made on the address that is connected
/// to, not on the name, so a name that resolves differently a moment later does not get around it.
/// </summary>
public static class OutboundAddressGuard
{
    /// <summary>
    /// True for an address that must not be contacted. Link-local addresses, where cloud metadata services live, always;
    /// loopback and private ones unless <paramref name="allowPrivate"/>.
    /// </summary>
    public static bool IsBlocked(IPAddress address, bool allowPrivate)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var v6 = address.GetAddressBytes();

            // NAT64 (64:ff9b::/96) and 6to4 (2002::/16) carry an IPv4 address.
            if (v6.AsSpan(0, 12).SequenceEqual(new byte[] { 0, 0x64, 0xff, 0x9b, 0, 0, 0, 0, 0, 0, 0, 0 }))
                return IsBlocked(new IPAddress(v6.AsSpan(12, 4)), allowPrivate);

            if (v6[0] == 0x20 && v6[1] == 0x02)
                return IsBlocked(new IPAddress(v6.AsSpan(2, 4)), allowPrivate);

            // The AWS metadata service has a unique local address.
            var isMetadata = address.Equals(IPAddress.Parse("fd00:ec2::254"));

            return address.IsIPv6LinkLocal || address.IsIPv6Multicast || address.Equals(IPAddress.IPv6Any) || isMetadata
                   || (!allowPrivate && (IPAddress.IsLoopback(address) || address.IsIPv6UniqueLocal || address.IsIPv6SiteLocal));
        }

        var b = address.GetAddressBytes();

        // Link-local, this network, multicast and reserved.
        if ((b[0] == 169 && b[1] == 254) || b[0] == 0 || b[0] >= 224)
            return true;

        return !allowPrivate && (b[0] == 10
                                 || b[0] == 127
                                 || (b[0] == 172 && b[1] is >= 16 and <= 31)
                                 || (b[0] == 192 && b[1] == 168)
                                 || (b[0] == 100 && b[1] is >= 64 and <= 127)
                                 || (b[0] == 192 && b[1] == 0 && b[2] == 0)
                                 || (b[0] == 198 && b[1] is 18 or 19));
    }

    /// <summary>
    /// The addresses of <paramref name="host"/> that may be contacted.
    /// </summary>
    public static async Task<IPAddress[]> ResolveAsync(string host, bool allowPrivate, CancellationToken cancellationToken)
        => [.. (await Dns.GetHostAddressesAsync(host, cancellationToken)).Where(address => !IsBlocked(address, allowPrivate))];

    /// <summary>
    /// A handler that connects only to addresses that may be contacted, and follows no redirects.
    /// </summary>
    public static SocketsHttpHandler CreateHandler(bool allowPrivate) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,

        // A proxy would connect in our place, where the address cannot be checked.
        UseProxy = allowPrivate,
        ConnectCallback = async (context, cancellationToken) =>
        {
            var addresses = await ResolveAsync(context.DnsEndPoint.Host, allowPrivate, cancellationToken);

            if (addresses.Length == 0)
                throw new HttpRequestException(HttpRequestError.ConnectionError, "The address may not be contacted.");

            var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

            try
            {
                await socket.ConnectAsync(addresses, context.DnsEndPoint.Port, cancellationToken);

                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    };
}
