using System.Linq.Expressions;

namespace Milvaion.Application.Interfaces.Files;

/// <summary>
/// How long files are kept, and which ones the retention service removes.
/// </summary>
public static class FileRetention
{
    /// <summary>
    /// When a new file expires. <paramref name="requestedDays"/> null takes the default; 0 asks to keep the file, which
    /// the maximum still caps; a positive value is capped by the maximum. Null means the file is kept.
    /// </summary>
    public static DateTime? ExpiresAt(DateTime now, int? requestedDays, FileStoreOptions options)
    {
        var max = Math.Max(0, options.MaxRetentionDays);
        var days = requestedDays is null ? Math.Max(0, options.DefaultRetentionDays) : Math.Max(0, requestedDays.Value);

        if (days == 0)
            days = max;
        else if (max > 0)
            days = Math.Min(days, max);

        return days == 0 ? null : now.AddDays(days);
    }

    /// <summary>
    /// Files the retention service removes at <paramref name="now"/>: past their expiry, or uploads that were started
    /// and not confirmed within <see cref="FileStoreOptions.PendingUploadHours"/>.
    /// </summary>
    public static Expression<Func<StoredFile, bool>> Expired(DateTime now, FileStoreOptions options)
    {
        var abandonedBefore = now.AddHours(-Math.Max(1, options.PendingUploadHours));

        return f => (f.ExpiresAt != null && f.ExpiresAt <= now)
                    || (f.Status == StoredFileStatus.Pending && f.CreationDate != null && f.CreationDate < abandonedBefore);
    }
}
