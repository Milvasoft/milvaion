using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Approvals;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Milvaion.Infrastructure.Services.Approvals;

/// <inheritdoc cref="IApprovalLinkService"/>
/// <remarks>
/// Token: base64url of version (1), approval id (16), token id (16), expiry in Unix seconds (8), length of the channel (1),
/// channel and address (UTF-8), a dot, and base64url of the HMAC-SHA256 of those bytes. The key is derived from the api key secret for this purpose only.
/// </remarks>
public sealed class ApprovalLinkService(MilvaionConfig config, IOptions<AlertingOptions> alertingOptions, IApprovalRecordStore store, IApproverRoleChecker roleChecker, TimeProvider timeProvider = null) : IApprovalLinkService
{
    private const byte _version = 1;
    private const int _headerSize = 1 + 16 + 16 + 8 + 1;
    private const int _channelMaxBytes = byte.MaxValue;
    private const int _addressMaxBytes = 1024;
    private const int _tokenMaxLength = 2048;

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc/>
    public string CreateUrl(Guid approvalId, string channel, string address, DateTime expiresAt)
    {
        if (string.IsNullOrWhiteSpace(alertingOptions.Value.MilvaionAppUrl))
            return null;

        // In the fragment, so that browsers send it neither to servers and their logs nor as a referrer.
        return alertingOptions.Value.BuildActionUrl($"/approvals/link#{CreateToken(approvalId, channel, address, expiresAt)}");
    }

    /// <inheritdoc/>
    public async Task<ApprovalLinkView> ViewAsync(string token, CancellationToken cancellationToken = default)
    {
        var (link, record) = await FindUsableAsync(token, cancellationToken);

        if (record is null)
            return null;

        return record.AllowWithoutSignIn ? ToView(link, record) : new ApprovalLinkView { SignInRequired = true };
    }

    /// <inheritdoc/>
    public async Task<(ApprovalLinkOutcome Outcome, ApprovalLinkView View)> OpenAsync(string token, int userId, CancellationToken cancellationToken = default)
    {
        var (link, record) = await FindUsableAsync(token, cancellationToken);

        if (record is null)
            return (ApprovalLinkOutcome.Unusable, null);

        if (!await roleChecker.HoldsAnyAsync(userId, record.ApproverRoles, record.ProjectId, cancellationToken))
            return (ApprovalLinkOutcome.NotAllowed, null);

        return (ApprovalLinkOutcome.Accepted, ToView(link, record));
    }

    /// <inheritdoc/>
    public async Task<ApprovalLinkOutcome> RespondAsUserAsync(string token, int userId, string userName, ApprovalAnswer answer, CancellationToken cancellationToken = default)
    {
        var (link, record) = await FindUsableAsync(token, cancellationToken);

        if (record is null)
            return ApprovalLinkOutcome.Unusable;

        if (!await roleChecker.HoldsAnyAsync(userId, record.ApproverRoles, record.ProjectId, cancellationToken))
            return ApprovalLinkOutcome.NotAllowed;

        return await RespondAsync(record, answer, new ApprovalDecision
        {
            ApprovalId = link.ApprovalId,
            TokenId = link.TokenId,
            RespondedBy = ApprovalResponderKind.User,
            UserId = userId,
            UserName = userName
        }, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<ApprovalLinkOutcome> RespondAsLinkAsync(string token, ApprovalAnswer answer, CancellationToken cancellationToken = default)
    {
        var (link, record) = await FindUsableAsync(token, cancellationToken);

        if (record is null)
            return ApprovalLinkOutcome.Unusable;

        if (!record.AllowWithoutSignIn)
            return ApprovalLinkOutcome.SignInRequired;

        return await RespondAsync(record, answer, new ApprovalDecision
        {
            ApprovalId = link.ApprovalId,
            TokenId = link.TokenId,
            RespondedBy = ApprovalResponderKind.Link,
            Channel = link.Channel,
            Address = link.Address
        }, cancellationToken);
    }

    internal string CreateToken(Guid approvalId, string channel, string address, DateTime expiresAt)
    {
        var channelBytes = Encoding.UTF8.GetBytes(channel ?? string.Empty);
        var addressBytes = Encoding.UTF8.GetBytes(address ?? string.Empty);

        if (channelBytes.Length > _channelMaxBytes)
            throw new ArgumentException("The channel is too long.", nameof(channel));

        if (addressBytes.Length > _addressMaxBytes)
            throw new ArgumentException("The address is too long.", nameof(address));

        var payload = new byte[_headerSize + channelBytes.Length + addressBytes.Length];

        payload[0] = _version;
        approvalId.TryWriteBytes(payload.AsSpan(1));
        Guid.NewGuid().TryWriteBytes(payload.AsSpan(17));
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(33), new DateTimeOffset(DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc)).ToUnixTimeSeconds());
        payload[41] = (byte)channelBytes.Length;
        channelBytes.CopyTo(payload, _headerSize);
        addressBytes.CopyTo(payload, _headerSize + channelBytes.Length);

        return $"{Base64Url.EncodeToString(payload)}.{Base64Url.EncodeToString(Sign(payload))}";
    }

    private async Task<ApprovalLinkOutcome> RespondAsync(ApprovalRecord record, ApprovalAnswer answer, ApprovalDecision decision, CancellationToken cancellationToken)
    {
        if (answer.Approved && record.RequiresForm)
            return ApprovalLinkOutcome.Unusable;

        // The store decides again, atomically: another answer may have arrived in between.
        var recorded = await store.TryRespondAsync(decision with { Approved = answer.Approved, Comment = answer.Comment, IpAddress = answer.IpAddress }, cancellationToken);

        return recorded ? ApprovalLinkOutcome.Accepted : ApprovalLinkOutcome.Unusable;
    }

    private static ApprovalLinkView ToView(Link link, ApprovalRecord record) => new()
    {
        Title = record.Title,
        Message = record.Message,
        ExpiresAt = record.ExpiresAt is { } expiresAt && expiresAt < link.ExpiresAt ? expiresAt : link.ExpiresAt,
        RequiresForm = record.RequiresForm
    };

    /// <summary>The link and its approval. The record is null when the link cannot be used (any more).</summary>
    private async Task<(Link Link, ApprovalRecord Record)> FindUsableAsync(string token, CancellationToken cancellationToken)
    {
        if (Read(token) is not { } link)
            return default;

        var record = await store.FindAsync(link.ApprovalId, link.TokenId, cancellationToken);

        return (link, record is { IsPending: true, TokenUsed: false } && !(record.ExpiresAt <= _timeProvider.GetUtcNow().UtcDateTime) ? record : null);
    }

    /// <summary>Reads a token. Null unless it is signed by this installation and has not expired.</summary>
    private Link? Read(string token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > _tokenMaxLength || token.Split('.') is not [var encodedPayload, var encodedSignature])
            return null;

        byte[] payload, signature;

        try
        {
            payload = Base64Url.DecodeFromChars(encodedPayload);
            signature = Base64Url.DecodeFromChars(encodedSignature);
        }
        catch (FormatException)
        {
            return null;
        }

        // The signature first: nothing in an unsigned token means anything.
        if (!CryptographicOperations.FixedTimeEquals(signature, Sign(payload)) || payload.Length < _headerSize || payload[0] != _version)
            return null;

        var expiresAt = DateTimeOffset.FromUnixTimeSeconds(BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(33)));

        if (expiresAt <= _timeProvider.GetUtcNow())
            return null;

        var channelLength = payload[41];

        return new Link(new Guid(payload.AsSpan(1, 16)),
                        new Guid(payload.AsSpan(17, 16)),
                        expiresAt.UtcDateTime,
                        Encoding.UTF8.GetString(payload.AsSpan(_headerSize, channelLength)),
                        Encoding.UTF8.GetString(payload.AsSpan(_headerSize + channelLength)));
    }

    private byte[] Sign(byte[] payload)
    {
        var secret = config.ApiKey?.Secret;

        if (string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException("Approval links need MilvaionConfig:ApiKey:Secret.");

        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret), outputLength: 32, info: "milvaion-approval-link-v1"u8.ToArray());

        return HMACSHA256.HashData(key, payload);
    }

    private readonly record struct Link(Guid ApprovalId, Guid TokenId, DateTime ExpiresAt, string Channel, string Address);
}

/// <summary>
/// Used until the workflow engine registers its store: there are no approvals, so no link can be used.
/// </summary>
public sealed class NoApprovalRecordStore : IApprovalRecordStore
{
    /// <inheritdoc/>
    public Task<ApprovalRecord> FindAsync(Guid approvalId, Guid tokenId, CancellationToken cancellationToken = default) => Task.FromResult<ApprovalRecord>(null);

    /// <inheritdoc/>
    public Task<bool> TryRespondAsync(ApprovalDecision decision, CancellationToken cancellationToken = default) => Task.FromResult(false);
}
