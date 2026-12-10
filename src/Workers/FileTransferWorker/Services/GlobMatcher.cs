using System.Text;
using System.Text.RegularExpressions;

namespace FileTransferWorker.Services;

/// <summary>
/// Matches paths against glob patterns.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>*</c> matches any characters except <c>/</c>, <c>?</c> one character except <c>/</c>.</item>
/// <item><c>**</c> matches across folders; <c>**/</c> also matches no folder at all, so <c>**/*.csv</c> matches <c>a.csv</c>.</item>
/// <item><c>[abc]</c>, <c>[a-z]</c> and <c>[!abc]</c> match one character of (or not of) a set.</item>
/// <item><c>{csv,txt}</c> matches one of the alternatives.</item>
/// <item>A pattern without <c>/</c> is matched against the file name only; with <c>/</c>, against the path relative to the listed folder.</item>
/// </list>
/// </remarks>
public sealed class GlobMatcher
{
    private readonly Regex _regex;
    private readonly bool _matchName;

    /// <summary>
    /// Creates a matcher. An empty pattern matches everything.
    /// </summary>
    public GlobMatcher(string pattern, bool ignoreCase = false)
    {
        Pattern = string.IsNullOrWhiteSpace(pattern) ? null : pattern.Trim().Replace('\\', '/').TrimStart('/');

        if (Pattern == null)
            return;

        _matchName = !Pattern.Contains('/');

        var options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);

        _regex = new Regex("^" + ToRegex(Pattern) + "$", options, TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// The pattern, or null when everything matches.
    /// </summary>
    public string Pattern { get; }

    /// <summary>
    /// Whether the file at <paramref name="relativePath"/> (below the listed folder, <c>/</c>-separated) matches.
    /// </summary>
    public bool IsMatch(string relativePath)
    {
        if (_regex == null)
            return true;

        var path = (relativePath ?? "").Replace('\\', '/').TrimStart('/');

        if (_matchName)
        {
            var slash = path.LastIndexOf('/');

            path = slash >= 0 ? path[(slash + 1)..] : path;
        }

        return _regex.IsMatch(path);
    }

    /// <summary>
    /// Shorthand for a one-off match.
    /// </summary>
    public static bool IsMatch(string pattern, string relativePath, bool ignoreCase = false) => new GlobMatcher(pattern, ignoreCase).IsMatch(relativePath);

    /// <summary>
    /// Converts a glob to a regular expression body (without anchors).
    /// </summary>
    public static string ToRegex(string glob)
    {
        var sb = new StringBuilder();
        var i = 0;

        while (i < glob.Length)
        {
            var c = glob[i];

            switch (c)
            {
                case '*':
                    if (i + 1 < glob.Length && glob[i + 1] == '*')
                    {
                        // "**/" matches zero or more folders; a bare "**" anything
                        if (i + 2 < glob.Length && glob[i + 2] == '/')
                        {
                            sb.Append("(?:.*/)?");
                            i += 3;
                        }
                        else
                        {
                            sb.Append(".*");
                            i += 2;
                        }
                    }
                    else
                    {
                        sb.Append("[^/]*");
                        i++;
                    }

                    break;

                case '?':
                    sb.Append("[^/]");
                    i++;
                    break;

                case '[':
                    var close = i + 2 < glob.Length ? glob.IndexOf(']', i + 2) : -1;

                    if (close < 0)
                    {
                        sb.Append(@"\[");
                        i++;
                        break;
                    }

                    var set = glob[(i + 1)..close];
                    var negate = set.StartsWith('!') || set.StartsWith('^');

                    if (negate)
                        set = set[1..];

                    sb.Append('[');

                    if (negate)
                        sb.Append('^');

                    foreach (var ch in set)
                        sb.Append(ch is '\\' or '[' or ']' or '^' ? "\\" + ch : ch.ToString());

                    sb.Append(']');
                    i = close + 1;
                    break;

                case '{':
                    var end = FindClosingBrace(glob, i);

                    if (end < 0)
                    {
                        sb.Append(@"\{");
                        i++;
                        break;
                    }

                    var alternatives = SplitAlternatives(glob[(i + 1)..end]);

                    sb.Append("(?:").Append(string.Join("|", alternatives.Select(ToRegex))).Append(')');
                    i = end + 1;
                    break;

                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    i++;
                    break;
            }
        }

        return sb.ToString();
    }

    private static int FindClosingBrace(string glob, int open)
    {
        var depth = 0;

        for (var i = open; i < glob.Length; i++)
        {
            if (glob[i] == '{')
                depth++;
            else if (glob[i] == '}' && --depth == 0)
                return i;
        }

        return -1;
    }

    private static List<string> SplitAlternatives(string body)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;

        for (var i = 0; i < body.Length; i++)
        {
            if (body[i] == '{')
                depth++;
            else if (body[i] == '}')
                depth--;
            else if (body[i] == ',' && depth == 0)
            {
                parts.Add(body[start..i]);
                start = i + 1;
            }
        }

        parts.Add(body[start..]);

        return parts;
    }
}
