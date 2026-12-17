using System.Reflection;

namespace Fulow.Application.Features.Ai.Assistant;

/// <summary>
/// The Fulow skill (<c>skills/fulow</c>), built into the server: the guide goes into the assistant's instructions, the
/// references are read with <c>read_guide</c>, and agents outside read the same files over MCP.
/// </summary>
public static class AssistantSkill
{
    /// <summary>The name of the tool that reads a reference.</summary>
    public const string ReadGuideTool = "read_guide";

    private const string _prefix = "Fulow.Skill.";

    private static readonly Lazy<IReadOnlyDictionary<string, string>> _files = new(() => Load(typeof(AssistantSkill).Assembly));

    /// <summary>The guide, without its front matter.</summary>
    public static string Guide => StripFrontMatter(Get("SKILL.md"));

    /// <summary>The short guide for small models.</summary>
    public static string Compact => Get("SKILL.compact.md");

    /// <summary>The topics of <see cref="Read"/>: the reference files, by name.</summary>
    public static IReadOnlyList<string> Topics => [.. _files.Value.Keys.Where(k => k.StartsWith("references.", StringComparison.Ordinal)).Select(k => k["references.".Length..^".md".Length]).Order(StringComparer.Ordinal)];

    /// <summary>A reference by topic, or null when there is no such topic.</summary>
    public static string Read(string topic)
    {
        var name = (topic ?? string.Empty).Trim().ToLowerInvariant();

        if (name.EndsWith(".md", StringComparison.Ordinal))
            name = name[..^3];

        if (name.StartsWith("references/", StringComparison.Ordinal))
            name = name["references/".Length..];

        return _files.Value.TryGetValue($"references.{name}.md", out var text) ? text : null;
    }

    private static string Get(string name) => _files.Value.TryGetValue(name, out var text) ? text : string.Empty;

    private static IReadOnlyDictionary<string, string> Load(Assembly assembly)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith(_prefix, StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(resource);
            using var reader = new StreamReader(stream);

            files[resource[_prefix.Length..]] = reader.ReadToEnd().Replace("\r\n", "\n").Trim();
        }

        return files;
    }

    private static string StripFrontMatter(string text)
    {
        if (!text.StartsWith("---", StringComparison.Ordinal))
            return text;

        var end = text.IndexOf("\n---", 3, StringComparison.Ordinal);

        return end < 0 ? text : text[(end + 4)..].Trim();
    }
}
