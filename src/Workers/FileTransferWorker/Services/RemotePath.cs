using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace FileTransferWorker.Services;

/// <summary>
/// Joins and normalizes <c>/</c>-separated paths of endpoints, keeping job paths inside the base path.
/// </summary>
public static class RemotePath
{
    /// <summary>
    /// Normalizes a path to the form <c>/a/b</c>: backslashes become slashes, empty and <c>.</c> segments are dropped and
    /// <c>..</c> removes the previous segment. The root is <c>/</c>.
    /// </summary>
    /// <exception cref="PermanentJobException">The path goes above the root, or contains a control character.</exception>
    public static string Normalize(string path)
    {
        var segments = new List<string>();

        foreach (var segment in Split(path))
        {
            if (segment == "..")
            {
                if (segments.Count == 0)
                    throw new PermanentJobException($"Path '{path}' goes above its root.");

                segments.RemoveAt(segments.Count - 1);
            }
            else
            {
                segments.Add(segment);
            }
        }

        return "/" + string.Join('/', segments);
    }

    /// <summary>
    /// Puts <paramref name="relative"/> below <paramref name="basePath"/>. A leading <c>/</c> in <paramref name="relative"/>
    /// means the base path itself, so a job can never name a path outside it.
    /// </summary>
    /// <exception cref="PermanentJobException">The path would leave the base path.</exception>
    public static string Combine(string basePath, string relative)
    {
        var root = Normalize(basePath);
        var inner = Normalize(relative);

        if (inner == "/")
            return root;

        return root == "/" ? inner : root + inner;
    }

    /// <summary>
    /// The last segment of a path.
    /// </summary>
    public static string GetFileName(string path)
    {
        var normalized = (path ?? "").Replace('\\', '/').TrimEnd('/');
        var slash = normalized.LastIndexOf('/');

        return slash >= 0 ? normalized[(slash + 1)..] : normalized;
    }

    /// <summary>
    /// The parent of a normalized path; the root's parent is the root.
    /// </summary>
    public static string GetParent(string path)
    {
        var normalized = Normalize(path);
        var slash = normalized.LastIndexOf('/');

        return slash <= 0 ? "/" : normalized[..slash];
    }

    /// <summary>
    /// The path of <paramref name="path"/> below <paramref name="root"/>, without a leading slash (<c>a/b.txt</c>).
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="path"/> is not below <paramref name="root"/>.</exception>
    public static string GetRelative(string root, string path)
    {
        var r = Normalize(root);
        var p = Normalize(path);

        if (r == "/")
            return p.TrimStart('/');

        if (p == r)
            return "";

        if (!p.StartsWith(r + "/", StringComparison.Ordinal))
            throw new ArgumentException($"'{path}' is not below '{root}'.", nameof(path));

        return p[(r.Length + 1)..];
    }

    /// <summary>
    /// Whether a job path names a folder to put files into rather than a file name (it ends with a slash).
    /// </summary>
    public static bool EndsWithSeparator(string path) => !string.IsNullOrEmpty(path) && (path.EndsWith('/') || path.EndsWith('\\'));

    private static IEnumerable<string> Split(string path)
    {
        if (string.IsNullOrEmpty(path))
            yield break;

        if (path.Any(char.IsControl))
            throw new PermanentJobException("A path cannot contain control characters.");

        foreach (var segment in path.Replace('\\', '/').Split('/'))
        {
            if (segment.Length == 0 || segment == ".")
                continue;

            yield return segment;
        }
    }
}
