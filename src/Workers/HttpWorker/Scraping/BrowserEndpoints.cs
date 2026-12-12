using System.Globalization;
using System.Net;

namespace HttpWorker.Scraping;

/// <summary>
/// Which browser addresses job data may send this worker to (HttpWorker:Browser:AllowedEndpoints).
/// </summary>
public static class BrowserEndpoints
{
    /// <summary>
    /// The endpoint as an absolute http, https, ws or wss URI, or null when it is not one.
    /// </summary>
    public static Uri Parse(string endpoint)
    {
        if (!Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri))
            return null;

        return uri.Scheme is "http" or "https" or "ws" or "wss" && string.IsNullOrEmpty(uri.UserInfo) ? uri : null;
    }

    /// <summary>
    /// Whether an entry of <paramref name="allowed"/> covers the endpoint. Entries are <c>*</c> (any), a host
    /// (<c>chrome</c>), a host and port (<c>10.0.0.12:9222</c>) or an IP range (<c>172.17.0.0/16</c>). Empty allows none.
    /// </summary>
    public static bool IsAllowed(Uri endpoint, IReadOnlyCollection<string> allowed)
    {
        if (endpoint == null || allowed == null || allowed.Count == 0)
            return false;

        var host = endpoint.IdnHost.Trim('[', ']');
        IPAddress.TryParse(host, out var address);

        foreach (var raw in allowed)
        {
            var entry = raw?.Trim();

            if (string.IsNullOrEmpty(entry))
                continue;

            if (entry == "*")
                return true;

            if (entry.Contains('/'))
            {
                if (address != null && IPNetwork.TryParse(entry, out var network) && network.Contains(address))
                    return true;

                continue;
            }

            var (entryHost, entryPort) = SplitHostPort(entry);

            if (entryPort != null && entryPort != endpoint.Port)
                continue;

            if (string.Equals(entryHost, host, StringComparison.OrdinalIgnoreCase))
                return true;

            if (address != null && IPAddress.TryParse(entryHost, out var entryAddress) && entryAddress.Equals(address))
                return true;
        }

        return false;
    }

    private static (string Host, int? Port) SplitHostPort(string entry)
    {
        // [::1]:9222, ::1, host:9222, host
        if (entry.StartsWith('['))
        {
            var close = entry.IndexOf(']');

            if (close < 0)
                return (entry, null);

            var host = entry[1..close];
            var rest = entry[(close + 1)..];

            return rest.StartsWith(':') && int.TryParse(rest[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var bracketPort) ? (host, bracketPort) : (host, null);
        }

        var colon = entry.LastIndexOf(':');

        if (colon > 0 && entry.IndexOf(':') == colon && int.TryParse(entry[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var port))
            return (entry[..colon], port);

        return (entry, null);
    }
}
