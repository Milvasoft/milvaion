using EmailWorker.Jobs;
using EmailWorker.Options;

namespace EmailWorker.Services;

/// <summary>
/// Limits on what job data may make an SMTP configuration send. Anyone who can create a job writes the job data, and the
/// mail goes out through the organization's authenticated SMTP account, so it passes SPF and DKIM.
/// </summary>
public static class EmailSendPolicy
{
    // Headers that say who sent the mail or how it travelled; job data has fields for the ones it may set
    private static readonly HashSet<string> _reservedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "From", "Sender", "Reply-To", "To", "Cc", "Bcc", "Return-Path", "Received", "Message-ID", "Date",
        "Authentication-Results", "Received-SPF", "DKIM-Signature", "Domainkey-Signature", "Resent-From", "Resent-Sender",
        "Resent-To", "Resent-Cc", "Resent-Bcc", "Resent-Date", "Resent-Message-ID", "Content-Type", "Content-Transfer-Encoding",
        "MIME-Version", "Disposition-Notification-To", "Return-Receipt-To"
    };

    /// <summary>
    /// Returns why the job may not send this mail through <paramref name="config"/>, or null if it may.
    /// </summary>
    public static string FindViolation(EmailJobData emailData, SmtpConfig config)
    {
        if (!string.IsNullOrWhiteSpace(emailData.FromEmail) && !IsAllowedSender(emailData.FromEmail, config))
            return $"Sender '{emailData.FromEmail}' is not allowed by this SMTP configuration (AllowFromOverride, AllowedFromAddresses).";

        var recipients = (emailData.To ?? []).Concat(emailData.Cc ?? []).Concat(emailData.Bcc ?? []).ToList();

        if (config.MaxRecipients > 0 && recipients.Count > config.MaxRecipients)
            return $"The mail has {recipients.Count} recipients; this SMTP configuration allows at most {config.MaxRecipients} (MaxRecipients).";

        if (config.AllowedRecipientDomains is { Count: > 0 })
        {
            var outside = recipients.Concat(string.IsNullOrWhiteSpace(emailData.ReplyTo) ? [] : [emailData.ReplyTo])
                                    .FirstOrDefault(address => !config.AllowedRecipientDomains.Any(domain => IsInDomain(address, domain)));

            if (outside != null)
                return $"Recipient '{outside}' is outside the allowed domains of this SMTP configuration (AllowedRecipientDomains).";
        }

        var reserved = emailData.CustomHeaders?.Keys.FirstOrDefault(name => _reservedHeaders.Contains(name.Trim()) || name.Trim().StartsWith("ARC-", StringComparison.OrdinalIgnoreCase));

        return reserved != null ? $"Custom header '{reserved}' cannot be set by job data." : null;
    }

    private static bool IsAllowedSender(string fromEmail, SmtpConfig config)
    {
        if (config.AllowFromOverride)
            return true;

        if (string.Equals(fromEmail.Trim(), config.DefaultFromEmail?.Trim(), StringComparison.OrdinalIgnoreCase))
            return true;

        return config.AllowedFromAddresses?.Any(allowed => string.Equals(fromEmail.Trim(), allowed?.Trim(), StringComparison.OrdinalIgnoreCase)) == true;
    }

    private static bool IsInDomain(string address, string domain)
    {
        var at = address?.LastIndexOf('@') ?? -1;

        if (at < 0 || string.IsNullOrWhiteSpace(domain))
            return false;

        var host = address[(at + 1)..].Trim().TrimEnd('>');
        domain = domain.Trim().TrimStart('@');

        return domain.StartsWith("*.", StringComparison.Ordinal)
            ? host.EndsWith(domain[1..], StringComparison.OrdinalIgnoreCase)
            : host.Equals(domain, StringComparison.OrdinalIgnoreCase);
    }
}
