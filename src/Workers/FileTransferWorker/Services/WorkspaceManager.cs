using FileTransferWorker.Options;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FileTransferWorker.Services;

/// <summary>
/// Hands out workspace folders and removes the ones nobody used for a while.
/// </summary>
/// <remarks>
/// A workspace lives at <c>{WorkingDirectory}/p{projectId}/{workspaceId}</c>. The project folder keeps jobs of one project
/// away from the files of another, even when they use the same workspace name.
/// </remarks>
public static partial class WorkspaceManager
{
    private static readonly Lock _cleanupGate = new();
    private static DateTime _lastCleanupUtc = DateTime.MinValue;

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,99}$")]
    private static partial Regex SafeName();

    /// <summary>
    /// The folder name of a workspace: the id itself when it is a plain name, otherwise a hash of it.
    /// </summary>
    public static string ToFolderName(string workspaceId)
    {
        var id = workspaceId?.Trim() ?? "";

        if (SafeName().IsMatch(id) && !id.Contains(".."))
            return id;

        return "h-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..32].ToLowerInvariant();
    }

    /// <summary>
    /// The workspace id a job uses: its own, or the occurrence id when it gives none.
    /// </summary>
    public static string GetWorkspaceId(string requested, Guid occurrenceId) => string.IsNullOrWhiteSpace(requested) ? occurrenceId.ToString("N") : requested.Trim();

    /// <summary>
    /// Creates (or touches) the workspace folder and returns its full path.
    /// </summary>
    public static string Open(FileTransferWorkerOptions options, int projectId, string workspaceId)
    {
        var root = Path.GetFullPath(options.WorkingDirectory);
        var folder = Path.Combine(root, "p" + projectId, ToFolderName(workspaceId));

        Directory.CreateDirectory(folder);

        // Marks it as used, for the clean-up
        Directory.SetLastWriteTimeUtc(folder, DateTime.UtcNow);

        return folder;
    }

    /// <summary>
    /// Deletes workspaces not touched for <see cref="FileTransferWorkerOptions.WorkspaceRetentionHours"/>. Runs at most every ten minutes.
    /// </summary>
    /// <returns>Number of workspaces deleted.</returns>
    public static int CleanupExpired(FileTransferWorkerOptions options, DateTime? nowUtc = null, bool force = false)
    {
        if (options.WorkspaceRetentionHours <= 0)
            return 0;

        var now = nowUtc ?? DateTime.UtcNow;

        lock (_cleanupGate)
        {
            if (!force && now - _lastCleanupUtc < TimeSpan.FromMinutes(10))
                return 0;

            _lastCleanupUtc = now;
        }

        var root = Path.GetFullPath(options.WorkingDirectory);

        if (!Directory.Exists(root))
            return 0;

        var cutoff = now.AddHours(-options.WorkspaceRetentionHours);
        var deleted = 0;

        foreach (var project in Directory.EnumerateDirectories(root, "p*"))
        {
            foreach (var workspace in Directory.EnumerateDirectories(project))
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(workspace) < cutoff)
                    {
                        Directory.Delete(workspace, recursive: true);
                        deleted++;
                    }
                }
                catch (IOException)
                {
                    // In use by a running job; the next clean-up tries again
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }

        return deleted;
    }
}
