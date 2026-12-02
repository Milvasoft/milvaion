using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces.Approvals;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace Milvaion.Infrastructure.Services.Approvals;

/// <inheritdoc cref="IApprovalLinkService"/>
/// <remarks>
/// Token: base64url of version (1), approval id (16), token id (16), expiry in Unix seconds (8) and responder (UTF-8), a dot,
/// and base64url of the HMAC-SHA256 of those bytes. The key is derived from the api key secret for this purpose only.
/// </remarks>
public sealed class ApprovalLinkService(MilvaionConfig config, IOptions<AlertingOptions> alertingOptions, IApprovalRecordStore store, TimeProvider timeProvider = null) : IApprovalLinkService
{
    private const byte _version = 1;
    private const int _headerSize = 1 + 16 + 16 + 8;
    private const int _responderMaxBytes = 400;
    private const int _tokenMaxLength = 1024;

    private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

    /// <inheritdoc/>
    public string CreateUrl(Guid approvalId, string responder, DateTime expiresAt)
    {
        if (string.IsNullOrWhiteSpace(alertingOptions.Value.MilvaionAppUrl))
            return null;

        // In the fragment, so that browsers send it neither to servers and their logs nor as a referrer.
        return alertingOptions.Value.BuildActionUrl($"/approvals/link#{CreateToken(approvalId, responder, expiresAt)}");
    }

    /// <inheritdoc/>
    public async Task<ApprovalLinkView> ViewAsync(string token, CancellationToken cancellationToken = default)
    {
        if (Read(token) is not { } link)
            return null;

        var record = await FindUsableAsync(link, cancellationToken);

        return record is null ? null : new ApprovalLinkView
        {
            Title = record.Title,
            Message = record.Message,
            Responder = link.Responder,
            ExpiresAt = record.ExpiresAt is { } expiresAt && expiresAt < link.ExpiresAt ? expiresAt : link.ExpiresAt,
            RequiresForm = record.RequiresForm
        };
    }

    /// <inheritdoc/>
    public async Task<bool> RespondAsync(string token, bool approved, string comment, string ipAddress, CancellationToken cancellationToken = default)
    {
        if (Read(token) is not { } link)
            return false;

        var record = await FindUsableAsync(link, cancellationToken);

        if (record is null || (approved && record.RequiresForm))
            return false;

        // The store decides again, atomically: another answer may have arrived in between.
        return await store.TryRespondAsync(new ApprovalDecision
        {
            ApprovalId = link.ApprovalId,
            TokenId = link.TokenId,
            Responder = link.Responder,
            Approved = approved,
            Comment = comment,
            IpAddress = ipAddress
        }, cancellationToken);
    }

    internal string CreateToken(Guid approvalId, string responder, DateTime expiresAt)
    {
        var responderBytes = Encoding.UTF8.GetBytes(responder ?? string.Empty);

        if (responderBytes.Length > _responderMaxBytes)
            throw new ArgumentException("The responder is too long.", nameof(responder));

        var payload = new byte[_headerSize + responderBytes.Length];

        payload[0] = _version;
        approvalId.TryWriteBytes(payload.AsSpan(1));
        Guid.NewGuid().TryWriteBytes(payload.AsSpan(17));
        BinaryPrimitives.WriteInt64BigEndian(payload.AsSpan(33), new DateTimeOffset(DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc)).ToUnixTimeSeconds());
        responderBytes.CopyTo(payload, _headerSize);

        return $"{Base64Url.EncodeToString(payload)}.{Base64Url.EncodeToString(Sign(payload))}";
    }

    private async Task<ApprovalRecord> FindUsableAsync(Link link, CancellationToken cancellationToken)
    {
        var record = await store.FindAsync(link.ApprovalId, link.TokenId, cancellationToken);

        return record is { IsPending: true, TokenUsed: false } && !(record.ExpiresAt <= _timeProvider.GetUtcNow().UtcDateTime) ? record : null;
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

        return new Link(new Guid(payload.AsSpan(1, 16)), new Guid(payload.AsSpan(17, 16)), expiresAt.UtcDateTime, Encoding.UTF8.GetString(payload.AsSpan(_headerSize)));
    }

    private byte[] Sign(byte[] payload)
    {
        var secret = config.ApiKey?.Secret;

        if (string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException("Approval links need MilvaionConfig:ApiKey:Secret.");

        var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(secret), outputLength: 32, info: "milvaion-approval-link-v1"u8.ToArray());

        return HMACSHA256.HashData(key, payload);
    }

    private readonly record struct Link(Guid ApprovalId, Guid TokenId, DateTime ExpiresAt, string Responder);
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
