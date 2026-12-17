using System.Reflection;
using System.Text;

namespace Fulow.Application.Features.Ai.Assistant;

/// <summary>
/// The product documentation, built into this assembly, searched by sections. Small enough to search in memory: no index,
/// no embeddings, the same with every model and provider.
/// </summary>
public static class AssistantDocs
{
    /// <summary>A section of a page: the text under one second-level heading, or the start of the page.</summary>
    /// <param name="Page">File name of the page without its extension, such as "35-ai-worker".</param>
    /// <param name="Title">Title of the page.</param>
    /// <param name="Heading">The heading of the section; null for the start of the page.</param>
    /// <param name="Text">The section, in Markdown.</param>
    public sealed record Section(string Page, string Title, string Heading, string Text)
    {
        /// <summary>Where it is: the page and the anchor of its heading.</summary>
        public string Reference => Heading == null ? Page : $"{Page}#{Anchor(Heading)}";
    }

    /// <summary>Longest text of one section in a result.</summary>
    public const int MaxSectionLength = 3_000;

    /// <summary>Sections a search returns at most.</summary>
    public const int MaxResults = 5;

    private const string _prefix = "Fulow.Docs.";

    private static readonly Lazy<IReadOnlyList<Section>> _sections = new(() => Load(typeof(AssistantDocs).Assembly));

    /// <summary>Every section of the documentation.</summary>
    public static IReadOnlyList<Section> Sections => _sections.Value;

    /// <summary>
    /// The sections that answer a query best, best first. Words in a heading or title weigh more than in the text, and rare
    /// words more than common ones.
    /// </summary>
    public static List<Section> Search(string query, int max = MaxResults) => Search(Sections, query, max);

    /// <inheritdoc cref="Search(string, int)"/>
    public static List<Section> Search(IReadOnlyList<Section> sections, string query, int max = MaxResults)
    {
        var words = AssistantText.Words(query);

        if (words.Count == 0 || sections.Count == 0)
            return [];

        // How many sections have a word: one in every section says nothing.
        var weights = words.ToDictionary(w => w, w => Math.Log(1 + sections.Count / (1.0 + sections.Count(s => AssistantText.Contains(s.Text, w) || AssistantText.Contains(s.Heading, w) || AssistantText.Contains(s.Title, w)))));

        return [.. sections.Select(s => (Section: s, Score: words.Sum(w => weights[w] * (3 * (AssistantText.Count(s.Heading, w) + AssistantText.Count(s.Title, w)) + Math.Min(5, AssistantText.Count(s.Text, w))))))
                           .Where(s => s.Score > 0)
                           .OrderByDescending(s => s.Score)
                           .Take(Math.Max(1, max))
                           .Select(s => s.Section)];
    }

    /// <summary>What docs_search answers.</summary>
    public static string Describe(IReadOnlyList<Section> found)
    {
        if (found.Count == 0)
            return "Nothing in the documentation matches. Try other words, or answer from what the tools show.";

        var text = new StringBuilder();

        foreach (var section in found)
        {
            var body = section.Text.Length > MaxSectionLength ? $"{section.Text[..MaxSectionLength]}\n..." : section.Text;

            text.Append($"--- {section.Title}{(section.Heading == null ? string.Empty : $" > {section.Heading}")} (docs: {section.Reference})\n{body}\n\n");
        }

        return text.ToString().TrimEnd();
    }

    /// <summary>Splits a page into sections.</summary>
    /// <param name="page">File name of the page without its extension.</param>
    /// <param name="markdown">The page.</param>
    public static List<Section> Split(string page, string markdown)
    {
        var lines = (markdown ?? string.Empty).Replace("\r\n", "\n").Split('\n');
        var start = 0;
        var title = page;

        // Front matter: its title names the page.
        if (lines.Length > 0 && lines[0].Trim() == "---")
        {
            var end = Array.FindIndex(lines, 1, l => l.Trim() == "---");

            if (end > 0)
            {
                title = lines[1..end].Where(l => l.StartsWith("title:", StringComparison.Ordinal)).Select(l => l["title:".Length..].Trim().Trim('"', '\'')).FirstOrDefault() ?? title;
                start = end + 1;
            }
        }

        var sections = new List<Section>();
        string heading = null;
        var body = new StringBuilder();
        var inCode = false;

        void Flush()
        {
            var text = body.ToString().Trim();

            if (text.Length > 0)
                sections.Add(new Section(page, title, heading, text));

            body.Clear();
        }

        foreach (var line in lines[start..])
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                inCode = !inCode;

            if (!inCode && line.StartsWith("## ", StringComparison.Ordinal))
            {
                Flush();
                heading = line[3..].Trim();

                continue;
            }

            body.Append(line).Append('\n');
        }

        Flush();

        return sections;
    }

    /// <summary>The anchor of a heading, as the portal makes it.</summary>
    public static string Anchor(string heading)
        => string.Concat((heading ?? string.Empty).Trim().ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : c is ' ' or '-' ? '-' : '\0').Where(c => c != '\0'));

    private static List<Section> Load(Assembly assembly)
    {
        var sections = new List<Section>();

        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(_prefix, StringComparison.Ordinal) && n.EndsWith(".md", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = assembly.GetManifestResourceStream(name);
            using var reader = new StreamReader(stream);

            sections.AddRange(Split(name[_prefix.Length..^".md".Length], reader.ReadToEnd()));
        }

        return sections;
    }
}

/// <summary>
/// Plain word matching for the assistant's searches: lower case, no short words, a plural "s" dropped.
/// </summary>
public static class AssistantText
{
    private static readonly HashSet<string> _stopWords = new(StringComparer.Ordinal)
    {
        "the", "and", "for", "how", "what", "with", "can", "does", "are", "you", "your", "this", "that", "from", "into", "when", "why", "which", "who", "use", "using",
        "bir", "ve", "ile", "nasıl", "nedir", "için", "bu", "şu", "ne",
    };

    /// <summary>The words of a query that are worth matching.</summary>
    public static List<string> Words(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        return [.. query.Split([' ', ',', '.', ';', ':', '/', '?', '!', '(', ')', '"', '\'', '`', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(w => w.ToLowerInvariant().Trim('-', '_', '*', '#'))
                        .Where(w => w.Length > 2 && !_stopWords.Contains(w))
                        .Select(w => w.Length > 4 && w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal) ? w[..^1] : w)
                        .Distinct()];
    }

    /// <summary>Whether a text holds a word, case ignored.</summary>
    public static bool Contains(string text, string word) => text != null && text.Contains(word, StringComparison.OrdinalIgnoreCase);

    /// <summary>How often a text holds a word, case ignored.</summary>
    public static int Count(string text, string word)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(word))
            return 0;

        var count = 0;

        for (var i = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(word, i + word.Length, StringComparison.OrdinalIgnoreCase))
            count++;

        return count;
    }
}
