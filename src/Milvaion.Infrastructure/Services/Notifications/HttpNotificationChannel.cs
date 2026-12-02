using Milvaion.Application.Dtos.AlertingDtos;
using Milvaion.Application.Interfaces;

namespace Milvaion.Infrastructure.Services.Notifications;

/// <summary>
/// Base of the channels that post to an HTTP address themselves.
/// </summary>
public abstract class HttpNotificationChannel(string name, IHttpClientFactory httpClientFactory) : INotificationChannel
{
    /// <summary>
    /// Name of the HTTP client. It does not follow redirects, and its requests are kept out of the logs because addresses
    /// carry keys.
    /// </summary>
    public const string HttpClientName = "notification-channel";

    /// <inheritdoc/>
    public string Name => name;

    /// <inheritdoc/>
    public async Task<ChannelResult> SendAsync(NotificationMessage message, CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = CreateRequest(message);
            using var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            // Only the status: the answer may come from anywhere.
            return response.IsSuccessStatusCode ? ChannelResult.Successful(Name) : ChannelResult.Failed(Name, $"HTTP {(int)response.StatusCode}");
        }
        catch (OperationCanceledException)
        {
            return ChannelResult.Failed(Name, "Timed out");
        }
        catch (HttpRequestException ex)
        {
            return ChannelResult.Failed(Name, ex.HttpRequestError.ToString());
        }
    }

    /// <summary>Builds the request.</summary>
    protected abstract HttpRequestMessage CreateRequest(NotificationMessage message);

    /// <summary>The links of a message that can be opened: absolute web addresses only.</summary>
    protected static IEnumerable<NotificationAction> LinksOf(NotificationMessage message)
        => (message.Actions ?? []).Prepend(new NotificationAction("View details", message.Link)).Where(a => IsWebAddress(a.Url));

    private static bool IsWebAddress(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
}
