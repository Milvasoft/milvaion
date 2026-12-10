using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using StorageWorker.Options;
using System.Net;
using System.Net.Sockets;

namespace StorageWorker.Services;

/// <summary>
/// Thrown when a URL source connection is refused by <see cref="UrlSourcePolicy"/>.
/// </summary>
public sealed class UrlSourceBlockedException(string message) : Exception(message);

/// <summary>
/// Decides which URLs an Upload job may fetch. URLs are checked up front, and every connection is checked again against the
/// address it actually dials, which covers redirects and DNS rebinding.
/// </summary>
public sealed class UrlSourcePolicy
{
    // Link-local covers the 169.254.169.254 cloud metadata endpoint
    private static readonly IPNetwork[] _privateNetworks =
    [
        IPNetwork.Parse("0.0.0.0/8"),
        IPNetwork.Parse("10.0.0.0/8"),
        IPNetwork.Parse("100.64.0.0/10"),
        IPNetwork.Parse("127.0.0.0/8"),
        IPNetwork.Parse("169.254.0.0/16"),
        IPNetwork.Parse("172.16.0.0/12"),
        IPNetwork.Parse("192.168.0.0/16"),
        IPNetwork.Parse("168.63.129.16/32"),
        IPNetwork.Parse("192.0.0.0/24"),
        IPNetwork.Parse("198.18.0.0/15"),
        IPNetwork.Parse("224.0.0.0/4"),
        IPNetwork.Parse("240.0.0.0/4"),
        IPNetwork.Parse("::/128"),
        IPNetwork.Parse("::1/128"),
        IPNetwork.Parse("fc00::/7"),
        IPNetwork.Parse("fe80::/10"),
        IPNetwork.Parse("fec0::/10"),
        IPNetwork.Parse("ff00::/8"),
        IPNetwork.Parse("64:ff9b::/96"),
        IPNetwork.Parse("64:ff9b:1::/48"),
        IPNetwork.Parse("2002::/16")
    ];

    private readonly StorageUrlSourceOptions _options;

    /// <summary>
    /// Creates the policy from the worker options.
    /// </summary>
    public UrlSourcePolicy(IOptions<StorageWorkerOptions> options) : this(options.Value.UrlSource ?? new StorageUrlSourceOptions())
    {
    }

    /// <summary>
    /// Creates the policy from URL source options.
    /// </summary>
    public UrlSourcePolicy(StorageUrlSourceOptions options) => _options = options;

    /// <summary>
    /// The options in force.
    /// </summary>
    public StorageUrlSourceOptions Options => _options;

    /// <summary>
    /// Refuses a URL the worker may not fetch.
    /// </summary>
    public Uri EnsureUrlAllowed(string url)
    {
        if (!_options.Enabled)
            throw new PermanentJobException("Uploads from a URL are disabled on this worker (StorageWorker:UrlSource:Enabled).");

        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new PermanentJobException("Url must be an absolute http or https URL.");

        if (!IsHostAllowed(uri.IdnHost))
            throw new PermanentJobException($"Host '{uri.IdnHost}' is not in StorageWorker:UrlSource:AllowedHosts.");

        if (IPAddress.TryParse(uri.IdnHost, out var address) && !IsAddressAllowed(address))
            throw new PermanentJobException($"Address {address} is not allowed as a URL source on this worker.");

        return uri;
    }

    /// <summary>
    /// Whether the host matches AllowedHosts (any host when the list is empty).
    /// </summary>
    public bool IsHostAllowed(string host)
    {
        if (_options.AllowedHosts is not { Count: > 0 })
            return true;

        return _options.AllowedHosts.Any(pattern => HostMatches(pattern, host));
    }

    /// <summary>
    /// Whether a connection to this address is allowed.
    /// </summary>
    public bool IsAddressAllowed(IPAddress address)
    {
        if (!_options.BlockPrivateNetworks)
            return true;

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        return !_privateNetworks.Any(n => n.Contains(address));
    }

    /// <summary>
    /// Makes a handler check every connection it opens.
    /// </summary>
    public void Apply(SocketsHttpHandler handler)
    {
        if (_options.BlockPrivateNetworks || _options.AllowedHosts?.Count > 0)
            handler.ConnectCallback = ConnectAsync;
    }

    internal static bool HostMatches(string pattern, string host)
    {
        if (string.IsNullOrWhiteSpace(pattern) || string.IsNullOrEmpty(host))
            return false;

        pattern = pattern.Trim();

        if (pattern.StartsWith("*.", StringComparison.Ordinal))
            return host.EndsWith(pattern[1..], StringComparison.OrdinalIgnoreCase) && host.Length > pattern.Length - 1;

        return string.Equals(pattern, host, StringComparison.OrdinalIgnoreCase);
    }

    private async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;

        if (!IsHostAllowed(host))
            throw new UrlSourceBlockedException($"Host '{host}' is not allowed as a URL source on this worker.");

        var addresses = IPAddress.TryParse(host, out var literal) ? [literal] : await Dns.GetHostAddressesAsync(host, cancellationToken);

        // Dial the checked addresses themselves so a second resolution cannot point elsewhere
        var allowed = addresses.Where(IsAddressAllowed).ToArray();

        if (allowed.Length == 0)
            throw new UrlSourceBlockedException($"Host '{host}' resolves only to addresses that are not allowed on this worker.");

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };

        try
        {
            await socket.ConnectAsync(allowed, context.DnsEndPoint.Port, cancellationToken);

            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
}
