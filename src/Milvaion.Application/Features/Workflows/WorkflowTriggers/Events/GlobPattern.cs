using System.Text;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;

/// <summary>
/// A file name pattern: <c>*</c> matches within one directory, <c>**</c> across directories, <c>?</c> one character,
/// <c>[abc]</c> and <c>[a-z]</c> one of the characters, and <c>{csv,txt}</c> one of the words. Paths use <c>/</c>.
/// </summary>
public sealed class GlobPattern
{
    private readonly Regex _regex;

    private GlobPattern(Regex regex) => _regex = regex;

    /// <summary>
    /// Reads a pattern.
    /// </summary>
    public static bool TryCreate(string pattern, out GlobPattern glob)
    {
        glob = null;

        if (string.IsNullOrWhiteSpace(pattern) || pattern.Length > 500)
            return false;

        var regex = new StringBuilder("^");
        var braces = 0;

        for (var i = 0; i < pattern.Length; i++)
        {
            var c = pattern[i];

            switch (c)
            {
                case '*' when i + 1 < pattern.Length && pattern[i + 1] == '*':
                    i++;

                    // "**/" also matches no directory at all.
                    if (i + 1 < pattern.Length && pattern[i + 1] == '/')
                    {
                        i++;
                        regex.Append("(?:.*/)?");
                    }
                    else
                    {
                        regex.Append(".*");
                    }

                    break;

                case '*':
                    regex.Append("[^/]*");
                    break;

                case '?':
                    regex.Append("[^/]");
                    break;

                case '[':
                    var end = pattern.IndexOf(']', i + 1);

                    if (end < 0 || end == i + 1)
                        return false;

                    var set = pattern[(i + 1)..end];
                    var negate = set.StartsWith('!');

                    regex.Append('[').Append(negate ? "^" : string.Empty).Append(Regex.Escape(negate ? set[1..] : set).Replace("\\-", "-")).Append(']');
                    i = end;
                    break;

                case '{':
                    braces++;
                    regex.Append("(?:");
                    break;

                case '}' when braces > 0:
                    braces--;
                    regex.Append(')');
                    break;

                case ',' when braces > 0:
                    regex.Append('|');
                    break;

                default:
                    regex.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }

        if (braces != 0)
            return false;

        regex.Append('$');

        try
        {
            glob = new GlobPattern(new Regex(regex.ToString(), RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100)));
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Whether a path (below the directory or prefix, with <c>/</c>) matches.
    /// </summary>
    public bool IsMatch(string path)
    {
        try
        {
            return path != null && _regex.IsMatch(path);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
