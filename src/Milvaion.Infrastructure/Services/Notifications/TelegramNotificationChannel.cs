using Milvaion.Application.Interfaces;
using System.Net;
using System.Net.Http.Json;
using System.Text;

namespace Milvaion.Infrastructure.Services.Notifications;

/// <summary>
/// Sends messages with a Telegram bot. The bot token is part of the address.
/// </summary>
public sealed class TelegramNotificationChannel(string name, NotificationChannelSettings settings, IHttpClientFactory httpClientFactory) : HttpNotificationChannel(name, httpClientFactory)
{
    // Telegram refuses texts over 4096 characters; the rest is left to the title and the links.
    private const int _bodyMaxLength = 3000;
    private const int _titleMaxLength = 300;

    /// <inheritdoc/>
    protected override HttpRequestMessage CreateRequest(NotificationMessage message)
    {
        var text = new StringBuilder();

        text.Append("<b>").Append(WebUtility.HtmlEncode(Truncate(message.Title, _titleMaxLength))).Append("</b>\n");
        text.Append("Severity: ").Append(message.Severity);

        if (!string.IsNullOrWhiteSpace(message.Category))
            text.Append("\nType: ").Append(WebUtility.HtmlEncode(Truncate(message.Category, _titleMaxLength)));

        if (!string.IsNullOrWhiteSpace(message.Body))
            text.Append("\n\n").Append(WebUtility.HtmlEncode(Truncate(message.Body, _bodyMaxLength)));

        return new HttpRequestMessage(HttpMethod.Post, $"https://api.telegram.org/bot{settings.BotToken}/sendMessage")
        {
            Content = JsonContent.Create(new
            {
                chat_id = settings.ChatId,
                text = text.ToString(),
                parse_mode = "HTML",
                link_preview_options = new { is_disabled = true },
                reply_markup = new { inline_keyboard = LinksOf(message).Select(link => new[] { new { text = link.Text, url = link.Url } }).ToArray() }
            })
        };
    }

    private static string Truncate(string value, int maxLength) => value is null || value.Length <= maxLength ? value : value[..(maxLength - 3)] + "...";
}
