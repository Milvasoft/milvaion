using Milvaion.Application.Audit;
using Milvaion.Application.Features.IdentityProviders;
using Milvaion.Application.Interfaces.Secrets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Features.AuditForwarders;

/// <summary>
/// Rules shared by the audit forwarder commands. The checks return a message key, or null when there is nothing to report.
/// </summary>
public static partial class AuditForwarderRules
{
    [GeneratedRegex(@"^[A-Za-z0-9._\-\[\]:]{1,255}$")]
    private static partial Regex HostPattern();

    // RFC 7230 token: the characters a header name may have.
    [GeneratedRegex(@"^[!#$%&'*+\-.^_`|~0-9A-Za-z]{1,100}$")]
    private static partial Regex HeaderNamePattern();

    // Headers the request sets itself: a credential put there would be dropped or would change where and how it is sent.
    private static bool IsReservedHeader(string name)
        => name.StartsWith("Content-", StringComparison.OrdinalIgnoreCase)
           || ((string[])["Host", "Transfer-Encoding", "Connection", "User-Agent"]).Contains(name, StringComparer.OrdinalIgnoreCase);

    [GeneratedRegex(@"^[\x21-\x7E]{1,48}$")]
    private static partial Regex AppNamePattern();

    /// <summary>Validates the name.</summary>
    public static string ValidateName(string name)
        => IdentityProviderRules.NamePattern().IsMatch(name?.Trim() ?? string.Empty) ? null : MessageKey.AuditForwarderInvalidName;

    /// <summary>Validates complete settings, with a kept secret filled in.</summary>
    public static string Validate(AuditForwarderType type, AuditForwarderSettings settings)
    {
        if (settings is null)
            return MessageKey.AuditForwarderSettingsRequired;

        switch (type)
        {
            case AuditForwarderType.Syslog:
                return HostPattern().IsMatch(settings.Host ?? string.Empty)
                       && settings.Port is null or (>= 1 and <= 65535)
                       && Enum.IsDefined(settings.Protocol)
                       && Enum.IsDefined(settings.Format)
                       && settings.Facility is >= 0 and <= 23
                       && AppNamePattern().IsMatch(settings.AppName ?? string.Empty)
                    ? null
                    : MessageKey.AuditForwarderInvalidSyslog;

            case AuditForwarderType.Http:
            case AuditForwarderType.Otlp:
                if (!IsUrl(settings.Url) || (type == AuditForwarderType.Http && !Enum.IsDefined(settings.HttpFormat)))
                    return MessageKey.AuditForwarderInvalidUrl;

                var hasName = !string.IsNullOrWhiteSpace(settings.AuthHeaderName);

                if (hasName && (!HeaderNamePattern().IsMatch(settings.AuthHeaderName.Trim()) || IsReservedHeader(settings.AuthHeaderName.Trim())))
                    return MessageKey.AuditForwarderInvalidHeader;

                if (!string.IsNullOrEmpty(settings.AuthHeaderValue) && (!hasName || settings.AuthHeaderValue.Contains('\r') || settings.AuthHeaderValue.Contains('\n')))
                    return MessageKey.AuditForwarderInvalidHeader;

                return null;

            default:
                return MessageKey.AuditForwarderInvalidType;
        }
    }

    /// <summary>
    /// Keeps only what <paramref name="type"/> uses. A blank header value is taken from <paramref name="stored"/>, unless the
    /// events would go to another host than it was entered for: that would hand the credential to whoever runs that host.
    /// </summary>
    public static AuditForwarderSettings Merge(AuditForwarderType type, AuditForwarderSettings updated, AuditForwarderSettings stored)
    {
        var filter = (Outcomes: (updated.Outcomes ?? []).Distinct().ToList(), Excluded: (updated.ExcludedActivities ?? []).Distinct().ToList());

        if (type == AuditForwarderType.Syslog)
        {
            return new AuditForwarderSettings
            {
                Host = updated.Host?.Trim(),
                Port = updated.Port,
                Protocol = updated.Protocol,
                Format = updated.Format,
                Facility = updated.Facility,
                AppName = string.IsNullOrWhiteSpace(updated.AppName) ? "milvaion" : updated.AppName.Trim(),
                Outcomes = filter.Outcomes,
                ExcludedActivities = filter.Excluded
            };
        }

        var url = updated.Url?.Trim();
        var headerName = updated.AuthHeaderName?.Trim();
        var sameDestination = stored is not null
                              && Uri.TryCreate(url, UriKind.Absolute, out var next) && Uri.TryCreate(stored.Url, UriKind.Absolute, out var previous)
                              && string.Equals(next.Scheme, previous.Scheme, StringComparison.OrdinalIgnoreCase)
                              && string.Equals(next.IdnHost, previous.IdnHost, StringComparison.OrdinalIgnoreCase)
                              && next.Port == previous.Port
                              && string.Equals(headerName, stored.AuthHeaderName, StringComparison.OrdinalIgnoreCase);

        return new AuditForwarderSettings
        {
            Url = url,
            HttpFormat = updated.HttpFormat,
            AuthHeaderName = string.IsNullOrEmpty(headerName) ? null : headerName,
            AuthHeaderValue = string.IsNullOrEmpty(headerName) ? null : string.IsNullOrEmpty(updated.AuthHeaderValue) ? (sameDestination ? stored.AuthHeaderValue : null) : updated.AuthHeaderValue,
            SplunkIndex = type == AuditForwarderType.Http ? updated.SplunkIndex?.Trim() : null,
            SplunkSourceType = type == AuditForwarderType.Http ? updated.SplunkSourceType?.Trim() : null,
            Outcomes = filter.Outcomes,
            ExcludedActivities = filter.Excluded
        };
    }

    /// <summary>Encrypts the settings into <paramref name="forwarder"/>. Its id and type must already be set.</summary>
    public static void Encrypt(ISecretCipher cipher, AuditForwarder forwarder, AuditForwarderSettings settings)
        => (forwarder.EncryptedSettings, forwarder.KeyId) = cipher.Encrypt(JsonSerializer.Serialize(settings), ContextFor(forwarder));

    /// <summary>Decrypts the settings of <paramref name="forwarder"/>.</summary>
    /// <exception cref="InvalidOperationException">The settings do not decrypt. The message never contains them.</exception>
    /// <exception cref="JsonException">The settings are not valid JSON.</exception>
    public static AuditForwarderSettings Decrypt(ISecretCipher cipher, AuditForwarder forwarder)
        => JsonSerializer.Deserialize<AuditForwarderSettings>(cipher.Decrypt(forwarder.EncryptedSettings, forwarder.KeyId, ContextFor(forwarder)))
           ?? throw new InvalidOperationException("The stored audit forwarder settings are empty.");

    private static string ContextFor(AuditForwarder forwarder) => $"milvaion-audit-forwarder:{forwarder.Id}:{forwarder.Type}";

    private static bool IsUrl(string value)
        => Uri.TryCreate(value?.Trim(), UriKind.Absolute, out var uri)
           && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
           && string.IsNullOrEmpty(uri.UserInfo);
}
