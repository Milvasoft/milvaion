using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Interfaces;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using MimeKit;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Triggers.Sources;

/// <summary>
/// A mail an IMAP folder holds, as a trigger's event.
/// </summary>
public sealed record MailItem(UniqueId Uid, string Key, JsonObject Event);

/// <summary>
/// Reads mail of an IMAP folder (MailKit). Only headers, the structure and the text and HTML parts are downloaded;
/// attachments are described, not read.
/// </summary>
/// <remarks>
/// How far it has read is the watermark <c>{uidValidity}:{lastUid}</c>. A folder whose UIDVALIDITY changed is read from
/// the start again; mail it already started runs for is known by its Message-Id and skipped.
/// </remarks>
public sealed class ImapMailSource(EventTriggerSecrets secrets, IOptions<EventTriggerOptions> options)
{
    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// An open folder.
    /// </summary>
    public sealed class Session(ImapClient client, IMailFolder folder) : IAsyncDisposable
    {
        /// <summary>The client.</summary>
        public ImapClient Client { get; } = client;

        /// <summary>The folder.</summary>
        public IMailFolder Folder { get; } = folder;

        /// <inheritdoc/>
        public async ValueTask DisposeAsync()
        {
            try
            {
                if (Client.IsConnected)
                    await Client.DisconnectAsync(true);
            }
            catch (Exception)
            {
                // Closing only.
            }

            Client.Dispose();
        }
    }

    /// <summary>
    /// Connects, signs in and opens the folder.
    /// </summary>
    /// <param name="trigger">The trigger.</param>
    /// <param name="config">Its settings.</param>
    /// <param name="readOnly">Opens the folder read-only, for a test.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="EventTriggerException">It cannot.</exception>
    public async Task<Session> OpenAsync(WorkflowTrigger trigger, EmailTriggerConfig config, bool readOnly, CancellationToken cancellationToken)
    {
        var password = await secrets.GetAsync(trigger, config.PasswordSecret, cancellationToken);
        var client = new ImapClient { Timeout = (int)_timeout.TotalMilliseconds };

        try
        {
            var socket = await TriggerNetwork.ConnectAsync(config.Host, config.Port, options.Value.AllowPrivateAddresses, cancellationToken);

            var security = config.Security switch
            {
                "ssl" => SecureSocketOptions.SslOnConnect,
                "starttls" => SecureSocketOptions.StartTls,
                _ => SecureSocketOptions.None,
            };

            await client.ConnectAsync(socket, config.Host, config.Port, security, cancellationToken);
            await client.AuthenticateAsync(config.Username, password, cancellationToken);

            var folder = string.Equals(config.Folder, "INBOX", StringComparison.OrdinalIgnoreCase) ? client.Inbox : await client.GetFolderAsync(config.Folder, cancellationToken);

            await folder.OpenAsync(readOnly || config.AfterProcessing == "none" ? FolderAccess.ReadOnly : FolderAccess.ReadWrite, cancellationToken);

            return new Session(client, folder);
        }
        catch (Exception ex) when (ex is not (EventTriggerException or OperationCanceledException))
        {
            client.Dispose();
            throw new EventTriggerException(Describe(ex));
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The mail to handle, oldest first, and the watermark after them.
    /// </summary>
    /// <param name="session">The open folder.</param>
    /// <param name="config">The settings.</param>
    /// <param name="watermark">How far it has read; null the first time.</param>
    /// <param name="max">Most mail to read.</param>
    /// <param name="newest">Reads the newest mail instead of the oldest, for a test.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The mail, and the watermark of the folder (the last mail when nothing is to be read).</returns>
    public async Task<(List<MailItem> Items, string Watermark)> ReadAsync(Session session, EmailTriggerConfig config, string watermark, int max, bool newest, CancellationToken cancellationToken)
    {
        try
        {
            var folder = session.Folder;
            var (validity, lastUid) = ParseWatermark(watermark);
            var sameFolder = validity == folder.UidValidity;

            // Without "only unread", mail that came before the trigger started is not read: it starts where the folder is.
            if (!config.UnseenOnly && !sameFolder && !newest)
                return ([], FormatWatermark(folder.UidValidity, folder.UidNext?.Id - 1 ?? 0));

            var query = (SearchQuery)SearchQuery.All;

            if (config.UnseenOnly)
                query = query.And(SearchQuery.NotSeen);

            if (config.FromContains != null)
                query = query.And(SearchQuery.FromContains(config.FromContains));

            if (config.SubjectContains != null)
                query = query.And(SearchQuery.SubjectContains(config.SubjectContains));

            if (sameFolder && lastUid > 0 && !newest)
                query = query.And(SearchQuery.Uids(new UniqueIdRange(new UniqueId(lastUid + 1), UniqueId.MaxValue)));

            var uids = (await folder.SearchAsync(query, cancellationToken)).OrderBy(u => u.Id).ToList();

            // UID ranges include the last UID when there is no newer one.
            uids.RemoveAll(u => sameFolder && !newest && u.Id <= lastUid);

            var selected = newest ? uids.TakeLast(max).ToList() : uids.Take(max).ToList();

            var items = new List<MailItem>();

            if (selected.Count > 0)
            {
                var request = new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Envelope | MessageSummaryItems.BodyStructure | MessageSummaryItems.Size | MessageSummaryItems.InternalDate)
                {
                    Headers = HeaderSet.All
                };

                foreach (var summary in (await folder.FetchAsync(selected, request, cancellationToken)).OrderBy(s => s.UniqueId.Id))
                    items.Add(await ToItemAsync(folder, summary, config, cancellationToken));
            }

            var next = !newest && items.Count > 0 ? items[^1].Uid.Id : (sameFolder ? lastUid : 0);

            return (items, FormatWatermark(folder.UidValidity, next));
        }
        catch (Exception ex) when (ex is not (EventTriggerException or OperationCanceledException))
        {
            throw new EventTriggerException(Describe(ex));
        }
    }

    /// <summary>
    /// Marks, moves or deletes a mail whose run was created.
    /// </summary>
    public async Task AfterAsync(Session session, EmailTriggerConfig config, UniqueId uid, CancellationToken cancellationToken)
    {
        try
        {
            switch (config.AfterProcessing)
            {
                case "markRead":
                    await session.Folder.StoreAsync(uid, new StoreFlagsRequest(StoreAction.Add, MessageFlags.Seen) { Silent = true }, cancellationToken);
                    break;

                case "move":
                    var target = await session.Client.GetFolderAsync(config.MoveToFolder, cancellationToken);
                    await session.Folder.MoveToAsync(uid, target, cancellationToken);
                    break;

                case "delete":
                    await session.Folder.StoreAsync(uid, new StoreFlagsRequest(StoreAction.Add, MessageFlags.Deleted) { Silent = true }, cancellationToken);
                    await session.Folder.ExpungeAsync([uid], cancellationToken);
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            throw new EventTriggerException($"The mail's run was started, but it could not be {(config.AfterProcessing == "markRead" ? "marked read" : config.AfterProcessing == "move" ? "moved" : "deleted")}: {Describe(ex)}");
        }
    }

    /// <summary>
    /// Reads <c>{uidValidity}:{lastUid}</c>.
    /// </summary>
    public static (uint Validity, uint LastUid) ParseWatermark(string watermark)
    {
        var parts = watermark?.Split(':');

        return parts is [var validity, var last] && uint.TryParse(validity, out var v) && uint.TryParse(last, out var l) ? (v, l) : (0, 0);
    }

    /// <summary>
    /// Writes <c>{uidValidity}:{lastUid}</c>.
    /// </summary>
    public static string FormatWatermark(uint validity, uint lastUid) => $"{validity}:{lastUid}";

    private static async Task<MailItem> ToItemAsync(IMailFolder folder, IMessageSummary summary, EmailTriggerConfig config, CancellationToken cancellationToken)
    {
        var envelope = summary.Envelope;
        string text = null;
        string html = null;

        if (summary.TextBody is BodyPart textPart && await folder.GetBodyPartAsync(summary.UniqueId, textPart, cancellationToken) is TextPart textEntity)
            text = Cut(textEntity.Text, config.MaxBodyChars);

        if (config.IncludeHtml && summary.HtmlBody is BodyPart htmlPart && await folder.GetBodyPartAsync(summary.UniqueId, htmlPart, cancellationToken) is TextPart htmlEntity)
            html = Cut(htmlEntity.Text, config.MaxBodyChars);

        var headers = new JsonObject();

        foreach (var header in summary.Headers ?? [])
        {
            var name = header.Field.ToLowerInvariant();

            headers[name] = headers[name] is JsonNode existing ? $"{existing.GetValue<string>()}, {header.Value}" : header.Value;
        }

        var attachments = new JsonArray();

        foreach (var attachment in summary.Attachments ?? [])
        {
            attachments.Add(new JsonObject
            {
                ["fileName"] = attachment.FileName,
                ["contentType"] = attachment.ContentType?.MimeType,
                ["size"] = attachment.Octets,
            });
        }

        var messageId = envelope?.MessageId;

        var @event = new JsonObject
        {
            ["messageId"] = messageId,
            ["uid"] = summary.UniqueId.Id,
            ["folder"] = folder.FullName,
            ["from"] = Addresses(envelope?.From),
            ["to"] = Addresses(envelope?.To),
            ["cc"] = Addresses(envelope?.Cc),
            ["replyTo"] = Addresses(envelope?.ReplyTo),
            ["subject"] = envelope?.Subject,
            ["date"] = (envelope?.Date ?? summary.InternalDate)?.UtcDateTime,
            ["size"] = summary.Size,
            ["headers"] = headers,
            ["text"] = text,
            ["html"] = html,
            ["attachments"] = attachments,
        };

        // A Message-Id names the mail wherever it is; without one, its UID in this folder does.
        var key = messageId != null
            ? EventTriggerExpressions.Key("mail", messageId)
            : EventTriggerExpressions.Key("mail", $"{folder.UidValidity}:{summary.UniqueId.Id}");

        return new MailItem(summary.UniqueId, key, @event);
    }

    private static JsonArray Addresses(InternetAddressList list)
    {
        var result = new JsonArray();

        foreach (var mailbox in list?.Mailboxes ?? [])
            result.Add(new JsonObject { ["name"] = string.IsNullOrEmpty(mailbox.Name) ? null : mailbox.Name, ["address"] = mailbox.Address });

        return result;
    }

    private static string Cut(string text, int max) => text == null || text.Length <= max ? text : text[..max];

    private static string Describe(Exception ex) => ex switch
    {
        AuthenticationException => "The mail server refused the user name or password.",
        FolderNotFoundException notFound => $"The folder '{notFound.FolderName}' does not exist.",
        ImapCommandException command => $"The mail server refused: {command.ResponseText}",
        SslHandshakeException => "The secure connection to the mail server failed. Check the port and the security setting.",
        _ => $"The mail server could not be read: {ex.Message}",
    };
}
