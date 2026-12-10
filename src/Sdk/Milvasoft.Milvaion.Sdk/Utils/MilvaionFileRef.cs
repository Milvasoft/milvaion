using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;

namespace Milvasoft.Milvaion.Sdk.Utils;

/// <summary>
/// A reference to a file kept in Milvaion's file store: <c>milvaion://&lt;project&gt;/&lt;scope&gt;/&lt;id&gt;/&lt;name&gt;</c>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>project</c> is the slug of the owning project. A ref is only resolved inside that project.</item>
/// <item><c>scope</c> says where the file came from: <c>occurrences</c> (written by a job), <c>runs</c> (written by a
/// workflow step) or <c>uploads</c> (uploaded from the dashboard or the API).</item>
/// <item><c>id</c> is the id of the file record. It alone identifies the file; the other parts are for people.</item>
/// <item><c>name</c> is the file name, percent-encoded.</item>
/// </list>
/// Refs are plain strings, so they travel in job data, job results and workflow step outputs like any other value.
/// </remarks>
public sealed partial record MilvaionFileRef
{
    /// <summary>
    /// The scheme of file refs, with the separator.
    /// </summary>
    public const string Prefix = "milvaion://";

    /// <summary>Scope of files written by a standalone job occurrence.</summary>
    public const string OccurrenceScope = "occurrences";

    /// <summary>Scope of files written by a workflow step.</summary>
    public const string RunScope = "runs";

    /// <summary>Scope of files uploaded from the dashboard or the API.</summary>
    public const string UploadScope = "uploads";

    /// <summary>
    /// Longest ref accepted.
    /// </summary>
    public const int MaxLength = 1024;

    private MilvaionFileRef(string project, string scope, Guid id, string name)
    {
        Project = project;
        Scope = scope;
        Id = id;
        Name = name;
    }

    /// <summary>Slug of the owning project.</summary>
    public string Project { get; }

    /// <summary>Where the file came from: occurrences, runs or uploads.</summary>
    public string Scope { get; }

    /// <summary>Id of the file record.</summary>
    public Guid Id { get; }

    /// <summary>File name (decoded).</summary>
    public string Name { get; }

    /// <summary>
    /// Builds a ref. Throws when a part is not valid.
    /// </summary>
    public static MilvaionFileRef Create(string project, string scope, Guid id, string name)
    {
        if (!IsSegment(project))
            throw new ArgumentException("The project must be a slug of lower case letters, digits and '-'.", nameof(project));

        if (!IsSegment(scope))
            throw new ArgumentException("The scope must be lower case letters, digits and '-'.", nameof(scope));

        if (id == Guid.Empty)
            throw new ArgumentException("The file id is required.", nameof(id));

        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("The file name is required.", nameof(name));

        return new MilvaionFileRef(project, scope, id, name);
    }

    /// <summary>
    /// Whether <paramref name="value"/> looks like a file ref (starts with <c>milvaion://</c>). Use <see cref="TryParse"/> to validate it.
    /// </summary>
    public static bool IsRef(string value) => value != null && value.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Parses a ref. Returns false for anything that is not a complete, valid ref.
    /// </summary>
    public static bool TryParse(string value, [NotNullWhen(true)] out MilvaionFileRef fileRef)
    {
        fileRef = null;

        if (!IsRef(value) || value.Length > MaxLength)
            return false;

        var parts = value[Prefix.Length..].Split('/');

        if (parts.Length != 4)
            return false;

        var project = parts[0].ToLowerInvariant();
        var scope = parts[1].ToLowerInvariant();

        if (!IsSegment(project) || !IsSegment(scope) || !Guid.TryParse(parts[2], out var id) || id == Guid.Empty || parts[3].Length == 0)
            return false;

        string name;

        try
        {
            name = Uri.UnescapeDataString(parts[3]);
        }
        catch (UriFormatException)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(name))
            return false;

        fileRef = new MilvaionFileRef(project, scope, id, name);

        return true;
    }

    /// <summary>
    /// Parses a ref or throws <see cref="FormatException"/>.
    /// </summary>
    public static MilvaionFileRef Parse(string value)
        => TryParse(value, out var fileRef) ? fileRef : throw new FormatException($"'{value}' is not a Milvaion file ref (milvaion://<project>/<scope>/<id>/<name>).");

    /// <summary>
    /// Finds every distinct ref in a text, such as job data or a step output, in the order they appear.
    /// </summary>
    public static IReadOnlyList<MilvaionFileRef> FindAll(string text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains(Prefix, StringComparison.OrdinalIgnoreCase))
            return [];

        var found = new List<MilvaionFileRef>();
        var seen = new HashSet<Guid>();

        foreach (Match match in RefPattern().Matches(text))
        {
            if (TryParse(match.Value, out var fileRef) && seen.Add(fileRef.Id))
                found.Add(fileRef);
        }

        return found;
    }

    /// <summary>
    /// The ref as text: <c>milvaion://project/scope/id/name</c>, with the name percent-encoded.
    /// </summary>
    public override string ToString() => $"{Prefix}{Project}/{Scope}/{Id:D}/{Uri.EscapeDataString(Name)}";

    private static bool IsSegment(string value) => !string.IsNullOrEmpty(value) && value.Length <= 100 && SegmentPattern().IsMatch(value);

    [GeneratedRegex("^[a-z0-9][a-z0-9-]*$")]
    private static partial Regex SegmentPattern();

    // Stops at characters that end a value in JSON, XML, a URL list or prose.
    [GeneratedRegex(@"milvaion://[A-Za-z0-9][A-Za-z0-9-]*/[A-Za-z0-9-]+/[0-9A-Fa-f-]{36}/[^\s""'<>\\,;)\]}]+", RegexOptions.IgnoreCase)]
    private static partial Regex RefPattern();
}
