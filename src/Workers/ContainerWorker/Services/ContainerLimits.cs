using System.Globalization;
using System.Text.RegularExpressions;

namespace ContainerWorker.Services;

/// <summary>
/// Parses Docker-style resource limits and image references.
/// </summary>
public static partial class ContainerLimits
{
    [GeneratedRegex(@"^\s*(?<value>\d+(\.\d+)?)\s*(?<unit>b|k|kb|kib|m|mb|mib|g|gb|gib|t|tb|tib)?\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MemoryRegex();

    /// <summary>
    /// Parses a memory size such as <c>512m</c>, <c>2g</c>, <c>256MiB</c> or <c>1048576</c> (bytes) into bytes. Units are
    /// binary (1k = 1024 bytes), as in <c>docker run --memory</c>. Returns false for anything else.
    /// </summary>
    public static bool TryParseMemory(string text, out long bytes)
    {
        bytes = 0;

        if (string.IsNullOrWhiteSpace(text))
            return false;

        var match = MemoryRegex().Match(text);

        if (!match.Success)
            return false;

        var value = decimal.Parse(match.Groups["value"].Value, CultureInfo.InvariantCulture);
        var unit = match.Groups["unit"].Success ? match.Groups["unit"].Value.ToLowerInvariant() : "b";

        decimal multiplier = unit[0] switch
        {
            'k' => 1024m,
            'm' => 1024m * 1024,
            'g' => 1024m * 1024 * 1024,
            't' => 1024m * 1024 * 1024 * 1024,
            _ => 1m,
        };

        var result = value * multiplier;

        if (result > long.MaxValue)
            return false;

        bytes = (long)Math.Floor(result);

        return bytes > 0;
    }

    /// <summary>
    /// CPUs as Docker's NanoCPUs (1 CPU = 1,000,000,000).
    /// </summary>
    public static long ToNanoCpus(double cpus) => cpus <= 0 ? 0 : (long)Math.Round(cpus * 1_000_000_000d);

    /// <summary>
    /// Adds <c>:latest</c> to an image reference that has neither a tag nor a digest, because the Docker API pulls every
    /// tag of a repository when none is given.
    /// </summary>
    public static string NormalizeImage(string image)
    {
        if (string.IsNullOrWhiteSpace(image))
            return image;

        image = image.Trim();

        if (image.Contains('@'))
            return image;

        var lastSlash = image.LastIndexOf('/');
        var lastColon = image.LastIndexOf(':');

        return lastColon > lastSlash ? image : image + ":latest";
    }

    /// <summary>
    /// Whether <paramref name="image"/> starts with one of <paramref name="prefixes"/>; an empty list allows every image.
    /// </summary>
    public static bool IsImageAllowed(string image, IReadOnlyCollection<string> prefixes)
    {
        if (prefixes is not { Count: > 0 })
            return true;

        return prefixes.Any(p => !string.IsNullOrWhiteSpace(p) && image.StartsWith(p.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
