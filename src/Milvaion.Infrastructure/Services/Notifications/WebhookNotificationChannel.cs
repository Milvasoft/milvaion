using Milvaion.Application.Interfaces;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Notifications;

/// <summary>
/// Posts messages as JSON. With a signing secret, the <c>X-Milvaion-Signature</c> header is the hex HMAC-SHA256 of
/// <c>{X-Milvaion-Timestamp}.{body}</c>.
/// </summary>
public sealed class WebhookNotificationChannel(string name, NotificationChannelSettings settings, IHttpClientFactory httpClientFactory) : HttpNotificationChannel(name, httpClientFactory)
{
    /// <summary>Header with the signature.</summary>
    public const string SignatureHeader = "X-Milvaion-Signature";

    /// <summary>Header with the Unix time the request was signed at.</summary>
    public const string TimestampHeader = "X-Milvaion-Timestamp";

    /// <inheritdoc/>
    protected override HttpRequestMessage CreateRequest(NotificationMessage message)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            message.Title,
            message.Body,
            Severity = message.Severity.ToString(),
            message.Category,
            message.Source,
            message.Link,
            Actions = message.Actions ?? [],
            message.ProjectId,
            message.Timestamp
        }, JsonSerializerOptions.Web);

        var request = new HttpRequestMessage(HttpMethod.Post, settings.WebhookUrl) { Content = new ByteArrayContent(body) };

        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };

        if (!string.IsNullOrEmpty(settings.SigningSecret))
        {
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture);

            request.Headers.Add(TimestampHeader, timestamp);
            request.Headers.Add(SignatureHeader, Sign(settings.SigningSecret, timestamp, body));
        }

        return request;
    }

    internal static string Sign(string secret, string timestamp, byte[] body)
    {
        byte[] signed = [.. Encoding.UTF8.GetBytes(timestamp + "."), .. body];

        return Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), signed));
    }
}
