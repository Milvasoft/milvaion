using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Interfaces;
using Milvaion.Infrastructure.Services.Notifications;
using System.Net;
using System.Net.Sockets;

namespace Milvaion.Infrastructure.Services.Triggers.Sources;

/// <summary>
/// Where event triggers may connect to: the rules of <see cref="OutboundAddressGuard"/>. Link-local addresses (cloud
/// metadata) never; loopback and private ones only when <c>MilvaionConfig:EventTriggers:AllowPrivateAddresses</c> is on.
/// </summary>
public static class TriggerNetwork
{
    /// <summary>
    /// The addresses of a host that may be reached.
    /// </summary>
    /// <exception cref="EventTriggerException">None may be reached, or the name is not known.</exception>
    public static async Task<IPAddress[]> ResolveAsync(string host, bool allowPrivate, CancellationToken cancellationToken)
    {
        IPAddress[] addresses;

        try
        {
            addresses = IPAddress.TryParse(host.Trim('[', ']'), out var literal)
                ? (OutboundAddressGuard.IsBlocked(literal, allowPrivate) ? [] : [literal])
                : await OutboundAddressGuard.ResolveAsync(host, allowPrivate, cancellationToken);
        }
        catch (SocketException ex)
        {
            throw new EventTriggerException($"The host '{host}' cannot be found: {ex.Message}");
        }

        return addresses.Length > 0
            ? addresses
            : throw new EventTriggerException(allowPrivate
                ? $"The host '{host}' may not be reached."
                : $"The host '{host}' may not be reached: it is a private or local address. An administrator can allow private addresses with MilvaionConfig:EventTriggers:AllowPrivateAddresses.");
    }

    /// <summary>
    /// Checks the hosts of a list of <c>host:port</c> (or of URIs).
    /// </summary>
    public static async Task CheckAsync(IEnumerable<string> hosts, bool allowPrivate, CancellationToken cancellationToken)
    {
        foreach (var host in hosts.Where(h => !string.IsNullOrWhiteSpace(h)).Distinct(StringComparer.OrdinalIgnoreCase))
            await ResolveAsync(host, allowPrivate, cancellationToken);
    }

    /// <summary>
    /// The host of <c>host:port</c>.
    /// </summary>
    public static string HostOf(string hostAndPort)
    {
        var text = hostAndPort.Trim();

        if (text.StartsWith('['))
            return text[..(text.IndexOf(']') + 1)];

        var colon = text.LastIndexOf(':');

        return colon > 0 ? text[..colon] : text;
    }

    /// <summary>
    /// A TCP socket connected to an address of the host that may be reached.
    /// </summary>
    public static async Task<Socket> ConnectAsync(string host, int port, bool allowPrivate, CancellationToken cancellationToken)
    {
        var addresses = await ResolveAsync(host, allowPrivate, cancellationToken);
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

        try
        {
            await socket.ConnectAsync(addresses, port, cancellationToken);
            return socket;
        }
        catch (SocketException ex)
        {
            socket.Dispose();
            throw new EventTriggerException($"{host}:{port} cannot be reached: {ex.Message}");
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}

/// <summary>
/// HTTP clients of the AWS SDK that connect only where <see cref="TriggerNetwork"/> allows.
/// </summary>
public sealed class GuardedAwsHttpClientFactory(bool allowPrivate) : Amazon.Runtime.HttpClientFactory
{
    /// <inheritdoc/>
    public override HttpClient CreateHttpClient(Amazon.Runtime.IClientConfig clientConfig) => new(OutboundAddressGuard.CreateHandler(allowPrivate));
}
