using System.Text;
using System.Text.RegularExpressions;

namespace Milvaion.Application.GitSync;

/// <summary>
/// Reads and writes the Milvaion files of a working directory, under the sync folder.
/// </summary>
public static partial class GitOpsWorkspace
{
    private static readonly string[] _folders = [GitOpsFormat.JobsFolder, GitOpsFormat.WorkflowsFolder, GitOpsFormat.CalendarsFolder];

    /// <summary>
    /// The sync folder as stored: forward slashes, no leading or trailing slash, empty for the root.
    /// </summary>
    /// <exception cref="ArgumentException">It leaves the repository (<c>..</c>), names the .git folder or uses other characters.</exception>
    public static string NormalizeFolder(string folder)
    {
        var text = (folder ?? string.Empty).Replace('\\', '/').Trim().Trim('/');

        if (text.Length == 0)
            return string.Empty;

        var segments = text.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (segments.Any(s => s is "." or ".." || s.Equals(".git", StringComparison.OrdinalIgnoreCase)) || !FolderPattern().IsMatch(text))
            throw new ArgumentException("The folder is a path inside the repository: letters, digits, '.', '_', '-' and '/', without '..' or '.git'.");

        return string.Join('/', segments);
    }

    /// <summary>
    /// The Milvaion files under the sync folder, with paths relative to it.
    /// </summary>
    public static List<GitOpsFile> ReadFiles(string workingDirectory, string folder)
    {
        var root = Root(workingDirectory, folder);
        var files = new List<GitOpsFile>();

        foreach (var sub in _folders)
        {
            var directory = Path.Combine(root, sub);

            if (!Directory.Exists(directory))
                continue;

            foreach (var file in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal))
            {
                var info = new FileInfo(file);

                // Links could point outside the repository.
                if (info.LinkTarget != null)
                    continue;

                if (info.Length > GitOpsFormat.MaxFileBytes)
                {
                    files.Add(new GitOpsFile($"{sub}/{info.Name}", new string(' ', GitOpsFormat.MaxFileBytes + 1)));
                    continue;
                }

                files.Add(new GitOpsFile($"{sub}/{info.Name}", File.ReadAllText(file, Encoding.UTF8)));
            }
        }

        return files;
    }

    /// <summary>
    /// Replaces the Milvaion files under the sync folder with <paramref name="files"/>. Other files of the repository stay.
    /// </summary>
    public static void WriteFiles(string workingDirectory, string folder, IEnumerable<GitOpsFile> files)
    {
        var root = Root(workingDirectory, folder);

        foreach (var sub in _folders)
        {
            var directory = Path.Combine(root, sub);

            if (Directory.Exists(directory))
                foreach (var file in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
                    File.Delete(file);
        }

        foreach (var file in files)
        {
            var target = Path.GetFullPath(Path.Combine(root, file.Path));

            if (!target.StartsWith(Path.GetFullPath(root), StringComparison.Ordinal))
                throw new InvalidOperationException($"'{file.Path}' is outside the sync folder.");

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, file.Content, new UTF8Encoding(false));
        }
    }

    private static string Root(string workingDirectory, string folder)
    {
        var normalized = NormalizeFolder(folder);

        return normalized.Length == 0 ? workingDirectory : Path.Combine(workingDirectory, normalized.Replace('/', Path.DirectorySeparatorChar));
    }

    [GeneratedRegex(@"^[A-Za-z0-9._/-]{1,300}$")]
    private static partial Regex FolderPattern();
}
