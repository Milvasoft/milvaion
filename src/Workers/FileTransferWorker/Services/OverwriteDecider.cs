using FileTransferWorker.Jobs;

namespace FileTransferWorker.Services;

/// <summary>
/// A file or folder of an endpoint. Paths are normalized endpoint paths (<c>/a/b.txt</c>).
/// </summary>
public sealed record RemoteEntry(string Name, string Path, bool IsDirectory, long Size, DateTimeOffset? Modified);

/// <summary>
/// What happens to one file whose target may already exist.
/// </summary>
public enum TransferDecision
{
    /// <summary>
    /// Write the file.
    /// </summary>
    Transfer,

    /// <summary>
    /// Leave the existing file.
    /// </summary>
    Skip,

    /// <summary>
    /// Stop the job.
    /// </summary>
    Fail
}

/// <summary>
/// Applies an <see cref="OverwritePolicy"/>.
/// </summary>
public static class OverwriteDecider
{
    /// <summary>
    /// Decides what to do with <paramref name="source"/> given what is at its target, if anything.
    /// </summary>
    /// <param name="policy">Policy of the job.</param>
    /// <param name="source">File to write.</param>
    /// <param name="existing">What is at the target path, or null when nothing is.</param>
    /// <param name="reason">Why the file is skipped or the job fails.</param>
    public static TransferDecision Decide(OverwritePolicy policy, RemoteEntry source, RemoteEntry existing, out string reason)
    {
        reason = null;

        if (existing == null)
            return TransferDecision.Transfer;

        if (existing.IsDirectory)
        {
            reason = $"'{existing.Path}' is a folder.";
            return TransferDecision.Fail;
        }

        switch (policy)
        {
            case OverwritePolicy.Overwrite:
                return TransferDecision.Transfer;

            case OverwritePolicy.Skip:
                reason = "Target exists.";
                return TransferDecision.Skip;

            case OverwritePolicy.IfNewer:
                // Without both times there is no way to tell, so the file is written rather than silently left stale
                if (source.Modified == null || existing.Modified == null || source.Modified > existing.Modified)
                    return TransferDecision.Transfer;

                reason = "Target is as new or newer.";
                return TransferDecision.Skip;

            case OverwritePolicy.IfSizeDiffers:
                if (source.Size != existing.Size)
                    return TransferDecision.Transfer;

                reason = "Target has the same size.";
                return TransferDecision.Skip;

            default:
                reason = $"Target '{existing.Path}' exists.";
                return TransferDecision.Fail;
        }
    }
}
