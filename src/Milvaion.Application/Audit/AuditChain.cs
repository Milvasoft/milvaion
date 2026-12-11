using System.Security.Cryptography;
using System.Text;

namespace Milvaion.Application.Audit;

/// <summary>
/// The tamper-evident chain of the audit log. Each sealed row stores the hash of the row before it and a hash of that
/// hash and its own content, so changing or removing a row breaks every hash after it.
/// </summary>
/// <remarks>
/// The rows are sealed in <see cref="ActivityLog.ChainIndex"/> order by one sealer at a time. Retention removes the oldest
/// rows, which only moves the start of the chain; a row missing in the middle, a changed row or a changed hash is found
/// by <see cref="Check"/>.
/// </remarks>
public static class AuditChain
{
    /// <summary>
    /// The content of a row that its hash covers. Every field is length-prefixed, so no two rows have the same content.
    /// </summary>
    public static string Canonical(ActivityLog log)
    {
        var builder = new StringBuilder(256);

        Append(builder, log.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Append(builder, log.ChainIndex?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        // Microseconds: what PostgreSQL keeps of the time.
        Append(builder, ((log.ActivityDate.UtcTicks - DateTimeOffset.UnixEpoch.UtcTicks) / 10).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Append(builder, log.ProjectId?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Append(builder, log.UserName);
        Append(builder, ((int)log.Activity).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Append(builder, log.ActorType is null ? null : ((int)log.ActorType).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Append(builder, log.IpAddress);
        Append(builder, log.UserAgent);
        Append(builder, log.TargetType);
        Append(builder, log.TargetId);
        Append(builder, log.Outcome is null ? null : ((int)log.Outcome).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Append(builder, log.Details);
        Append(builder, log.CorrelationId);

        return builder.ToString();
    }

    /// <summary>
    /// The hash of a row whose chain index is set, following the row whose hash is <paramref name="previousHash"/>.
    /// </summary>
    public static string ComputeHash(string previousHash, ActivityLog log)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{previousHash ?? string.Empty}\n{Canonical(log)}")));

    /// <summary>
    /// Seals <paramref name="log"/> as the row after the one at <paramref name="previousIndex"/> with <paramref name="previousHash"/> (both null for the first row of the chain).
    /// </summary>
    public static void Seal(ActivityLog log, long? previousIndex, string previousHash)
    {
        log.ChainIndex = (previousIndex ?? 0) + 1;
        log.PreviousHash = previousHash;
        log.Hash = ComputeHash(previousHash, log);
    }

    /// <summary>
    /// Checks a sealed row against the row before it in the chain (null for the first row read). Returns what is wrong,
    /// or null when the row is intact.
    /// </summary>
    public static string Check(ActivityLog previous, ActivityLog log)
    {
        if (log.ChainIndex is null || log.Hash is null)
            return "The row is not sealed.";

        if (previous is not null)
        {
            if (log.ChainIndex != previous.ChainIndex + 1)
                return $"Rows {previous.ChainIndex + 1} to {log.ChainIndex - 1} of the chain are missing.";

            if (!string.Equals(log.PreviousHash, previous.Hash, StringComparison.Ordinal))
                return "The row does not follow the row before it: that row, or this one, was changed.";
        }

        return string.Equals(ComputeHash(log.PreviousHash, log), log.Hash, StringComparison.Ordinal) ? null : "The content of the row does not match its hash: it was changed after it was sealed.";
    }

    private static void Append(StringBuilder builder, string value)
    {
        if (value is null)
        {
            builder.Append("-1:|");
            return;
        }

        builder.Append(value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)).Append(':').Append(value).Append('|');
    }
}
