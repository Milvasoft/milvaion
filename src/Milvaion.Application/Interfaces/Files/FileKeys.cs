using System.Text;

namespace Milvaion.Application.Interfaces.Files;

/// <summary>
/// Builds object keys and checks names. Keys are <c>[prefix]&lt;projectId&gt;/&lt;scope&gt;/&lt;fileId&gt;/&lt;safe name&gt;</c>:
/// the project id rather than its slug, so renaming a project never moves objects, and the file id first, so two files
/// of the same name never collide.
/// </summary>
public static class FileKeys
{
    /// <summary>Longest name kept in a key.</summary>
    public const int MaxKeyNameLength = 150;

    /// <summary>Longest file name accepted.</summary>
    public const int MaxNameLength = 255;

    /// <summary>MIME type used when none is given.</summary>
    public const string DefaultContentType = "application/octet-stream";

    /// <summary>
    /// Key of a file's object.
    /// </summary>
    public static string Build(string prefix, int projectId, string scope, Guid fileId, string name)
        => $"{NormalizePrefix(prefix)}{projectId}/{scope}/{fileId:N}/{SafeName(name)}";

    /// <summary>
    /// Key prefix of every object of a project, for listing.
    /// </summary>
    public static string ProjectPrefix(string prefix, int projectId) => $"{NormalizePrefix(prefix)}{projectId}/";

    /// <summary>
    /// The prefix with exactly one trailing '/', or empty.
    /// </summary>
    public static string NormalizePrefix(string prefix)
    {
        var trimmed = (prefix ?? string.Empty).Trim().Trim('/');

        return trimmed.Length == 0 ? string.Empty : trimmed + "/";
    }

    /// <summary>
    /// A name usable in a key and on any file system: letters, digits, '.', '-' and '_' kept, anything else '_', no
    /// leading dots, at most <see cref="MaxKeyNameLength"/> characters with the extension kept.
    /// </summary>
    public static string SafeName(string name)
    {
        var fileName = FileNameOf(name);
        var builder = new StringBuilder(fileName.Length);

        foreach (var c in fileName)
            builder.Append(char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_');

        var safe = builder.ToString().TrimStart('.');

        if (safe.Length == 0 || safe.All(c => c == '_'))
            safe = "file";

        if (safe.Length > MaxKeyNameLength)
        {
            var extension = Path.GetExtension(safe);

            if (extension.Length > 20)
                extension = string.Empty;

            safe = safe[..(MaxKeyNameLength - extension.Length)] + extension;
        }

        return safe;
    }

    /// <summary>
    /// The last part of a path the uploader sent ("C:\\temp\\a.csv" and "dir/a.csv" both give "a.csv"), trimmed.
    /// </summary>
    public static string FileNameOf(string name)
    {
        var value = (name ?? string.Empty).Trim();
        var cut = value.LastIndexOfAny(['/', '\\']);

        return (cut >= 0 ? value[(cut + 1)..] : value).Trim();
    }

    /// <summary>
    /// The error with a file name, or null when it can be used: not empty, at most <see cref="MaxNameLength"/>
    /// characters, no control characters, not "." or "..".
    /// </summary>
    public static string ValidateName(string name)
    {
        var fileName = FileNameOf(name);

        if (fileName.Length == 0)
            return "A file name is required.";

        if (fileName.Length > MaxNameLength)
            return $"A file name may have at most {MaxNameLength} characters.";

        if (fileName is "." or "..")
            return "The file name is not valid.";

        if (fileName.Any(char.IsControl))
            return "The file name must not contain control characters.";

        return null;
    }

    /// <summary>
    /// A MIME type that is safe to store and send back: <c>type/subtype</c> with no parameters other than a charset,
    /// otherwise <see cref="DefaultContentType"/>.
    /// </summary>
    public static string NormalizeContentType(string contentType)
    {
        var value = (contentType ?? string.Empty).Trim();

        if (value.Length is 0 or > 255)
            return DefaultContentType;

        var main = value.Split(';')[0].Trim().ToLowerInvariant();
        var slash = main.IndexOf('/');

        if (slash <= 0 || slash == main.Length - 1 || main.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '/' or '.' or '+' or '-' or '_')))
            return DefaultContentType;

        return main;
    }
}
