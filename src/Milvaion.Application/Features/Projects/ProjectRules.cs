using System.Text.RegularExpressions;

namespace Milvaion.Application.Features.Projects;

/// <summary>
/// Shape of project names, slugs and colors.
/// </summary>
public static partial class ProjectRules
{
    /// <summary>Longest name.</summary>
    public const int MaxNameLength = 100;

    /// <summary>Longest description.</summary>
    public const int MaxDescriptionLength = 500;

    /// <summary>
    /// Slugs that cannot be taken: <c>all</c> is kept for an all-projects view, the others for routes.
    /// </summary>
    public static readonly IReadOnlySet<string> ReservedSlugs = new HashSet<string>(StringComparer.Ordinal) { "all", "new", "none", "api", "system", "instance" };

    /// <summary>
    /// 2 to 40 lowercase letters, digits and dashes, starting and ending with a letter or digit.
    /// </summary>
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,38}[a-z0-9]$", RegexOptions.CultureInvariant)]
    public static partial Regex SlugPattern();

    /// <summary>
    /// <c>#rrggbb</c>.
    /// </summary>
    [GeneratedRegex("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant)]
    public static partial Regex ColorPattern();

    /// <summary>
    /// Why <paramref name="slug"/> cannot be used, or null.
    /// </summary>
    public static string CheckSlug(string slug)
    {
        if (string.IsNullOrWhiteSpace(slug) || !SlugPattern().IsMatch(slug))
            return "The slug must be 2 to 40 lowercase letters, digits and dashes, and start and end with a letter or digit.";

        if (slug.Contains("--", StringComparison.Ordinal))
            return "The slug cannot contain two dashes in a row.";

        return ReservedSlugs.Contains(slug) ? $"'{slug}' is reserved. Choose another slug." : null;
    }

    /// <summary>
    /// A slug made from a name, for the form to suggest.
    /// </summary>
    public static string SuggestSlug(string name)
    {
        var slug = NonSlugCharacters().Replace((name ?? string.Empty).Trim().ToLowerInvariant(), "-").Trim('-');

        slug = Dashes().Replace(slug, "-");

        return slug.Length > 40 ? slug[..40].TrimEnd('-') : slug;
    }

    /// <summary>
    /// The color in lower case, or null when none was given.
    /// </summary>
    public static string NormalizeColor(string color) => string.IsNullOrWhiteSpace(color) ? null : color.Trim().ToLowerInvariant();

    [GeneratedRegex("[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonSlugCharacters();

    [GeneratedRegex("-{2,}", RegexOptions.CultureInvariant)]
    private static partial Regex Dashes();
}
