using Milvaion.Application.Dtos.AlertingDtos;
using Milvaion.Application.Interfaces;

namespace Milvaion.Infrastructure.Services.Notifications;

/// <summary>
/// Hands out the HTTP clients that do not reach private addresses, for channels a project manages itself.
/// </summary>
public sealed class ProjectHttpClientFactory(IHttpClientFactory inner) : IHttpClientFactory
{
    /// <summary>Added to the name of a channel's HTTP client.</summary>
    public const string Suffix = ".project";

    /// <inheritdoc/>
    public HttpClient CreateClient(string name) => inner.CreateClient(name + Suffix);
}

/// <summary>
/// Sends through a channel only while its host is not a private address. For channels that do not use HTTP.
/// </summary>
public sealed class HostCheckedChannel(INotificationChannel inner, string host) : INotificationChannel
{
    /// <inheritdoc/>
    public string Name => inner.Name;

    /// <inheritdoc/>
    public IReadOnlyList<string> Addresses => inner.Addresses;

    /// <inheritdoc/>
    public async Task<ChannelResult> SendAsync(NotificationMessage message, CancellationToken cancellationToken = default)
    {
        try
        {
            if ((await OutboundAddressGuard.ResolveAsync(host, allowPrivate: false, cancellationToken)).Length == 0)
                return ChannelResult.Failed(Name, "The address may not be contacted.");
        }
        catch (System.Net.Sockets.SocketException)
        {
            return ChannelResult.Failed(Name, "The host was not found.");
        }

        return await inner.SendAsync(message, cancellationToken);
    }
}
