using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Workflows;

/// <summary>
/// The name expressions use for a step.
/// </summary>
public static partial class WorkflowStepKey
{
    private const int _maxLength = 50;

    [GeneratedRegex(@"\A[a-z][a-z0-9_]{0,49}\z")]
    private static partial Regex Pattern();

    /// <summary>
    /// Whether a key is well formed.
    /// </summary>
    public static bool IsValid(string key) => key != null && Pattern().IsMatch(key);

    /// <summary>
    /// Makes a key out of a step name that is not in <paramref name="taken"/>, and adds it there.
    /// </summary>
    public static string Create(string stepName, HashSet<string> taken)
    {
        var text = new StringBuilder();

        // Accents become separate characters that are dropped; the dotless i has no such form.
        foreach (var c in (stepName ?? string.Empty).Replace('ı', 'i').Normalize(NormalizationForm.FormD).ToLowerInvariant())
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
                continue;

            if (char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c))
                text.Append(c);
            else if (text.Length > 0 && text[^1] != '_')
                text.Append('_');
        }

        var slug = text.ToString().TrimEnd('_');

        if (slug.Length == 0 || !char.IsAsciiLetterLower(slug[0]))
            slug = $"step_{slug}".TrimEnd('_');

        if (slug.Length > _maxLength)
            slug = slug[.._maxLength].TrimEnd('_');

        var key = slug;

        for (var i = 2; !taken.Add(key); i++)
        {
            var suffix = $"_{i}";
            key = string.Concat(slug.AsSpan(0, Math.Min(slug.Length, _maxLength - suffix.Length)), suffix);
        }

        return key;
    }
}
