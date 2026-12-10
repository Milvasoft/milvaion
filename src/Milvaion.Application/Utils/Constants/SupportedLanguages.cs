using Milvasoft.Core.MultiLanguage.Manager;
using System.Globalization;

namespace Milvaion.Application.Utils.Constants;

/// <summary>
/// The languages Milvaion answers in: the cultures of the SharedResource resx files and of the panel.
/// </summary>
/// <remarks>
/// The library seed (<see cref="LanguagesSeed"/>) lists fifteen languages, has Turkish as the default and Chinese under the
/// obsolete "zh-CHS" code. Milvaion keeps its order, so the ids of existing rows do not move, and corrects it: English is the
/// default, the languages that have translations are the supported ones, and Chinese is "zh-CN".
/// </remarks>
public static class SupportedLanguages
{
    /// <summary>
    /// The default culture: requests without a supported Accept-Language, and background work, use it unless
    /// MilvaionConfig:DefaultLanguage names another supported one.
    /// </summary>
    public const string DefaultCode = "en-US";

    /// <summary>
    /// Supported culture codes, default first.
    /// </summary>
    public static IReadOnlyList<string> Codes { get; } = ["en-US", "tr-TR", "ja-JP", "zh-CN", "fr-FR"];

    /// <summary>
    /// The obsolete code of Simplified Chinese in the library seed.
    /// </summary>
    public const string LegacyChineseCode = "zh-CHS";

    private static readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en-US"] = "English",
        ["tr-TR"] = "Türkçe",
        ["ja-JP"] = "日本語",
        ["zh-CN"] = "简体中文",
        ["fr-FR"] = "Français",
    };

    /// <summary>
    /// Whether the culture code is one of <see cref="Codes"/> (case-insensitive).
    /// </summary>
    public static bool IsSupported(string code) => !string.IsNullOrWhiteSpace(code) && Codes.Any(c => string.Equals(c, code, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The supported code as written in <see cref="Codes"/>, or null.
    /// </summary>
    public static string Normalize(string code) => Codes.FirstOrDefault(c => string.Equals(c, code?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The configured default when it is supported, otherwise <see cref="DefaultCode"/>.
    /// </summary>
    public static string ResolveDefault(string configured) => Normalize(configured) ?? DefaultCode;

    /// <summary>
    /// Supported cultures, for request localization.
    /// </summary>
    public static CultureInfo[] Cultures => [.. Codes.Select(c => new CultureInfo(c))];

    /// <summary>
    /// Rows of the Languages table for a new installation, in the order of the library seed.
    /// </summary>
    public static IEnumerable<(string Code, string Name, bool IsDefault, bool Supported)> Seed(string defaultCode = DefaultCode)
    {
        foreach (var language in LanguagesSeed.Seed)
        {
            var code = language.Code == LegacyChineseCode ? "zh-CN" : language.Code;
            var supported = IsSupported(code);

            yield return (code, supported ? _names[code] : language.Name, string.Equals(code, defaultCode, StringComparison.OrdinalIgnoreCase), supported);
        }
    }
}
