using Fulow.Application.Interfaces.Ai;
using System.Text;
using System.Text.Json;

namespace Fulow.Application.Features.Ai.Assistant;

/// <summary>
/// Which tools the model gets. Sending all of them on every call costs input and makes small models choose worse, so the
/// model starts with a core set and <see cref="FindTool"/>, whose description names every other tool. A tool it finds, or
/// calls by name, stays available for the rest of the conversation.
/// </summary>
public static class AssistantToolCatalog
{
    /// <summary>Name of the tool that finds and loads the others.</summary>
    public const string FindTool = "find_tools";

    /// <summary>Most tools one search loads.</summary>
    public const int MaxFound = 8;

    /// <summary>Most tools a conversation can have loaded besides the core set.</summary>
    public const int MaxLoaded = 40;

    /// <summary>
    /// Tools every conversation has: reading the common things and finding out what went wrong. Everything that changes
    /// something is found first.
    /// </summary>
    public static readonly IReadOnlySet<string> Core = new HashSet<string>(StringComparer.Ordinal)
    {
        "get_overview", "get_system_health",
        "list_jobs", "get_job",
        "list_workflows", "get_workflow",
        "list_workflow_runs", "get_workflow_run",
        "list_occurrences", "get_occurrence",
        "list_failures", "summarize_failures", "get_failure",
        "list_workers",
        "summarize_logs", "search_logs",
        "docs_search", "read_guide", "memory_search", "remember",
        AssistantUiTools.OpenPage, AssistantUiTools.ShowResult, AssistantEditor.ProposeDraft,
    };

    // Words a user says for what tools call otherwise; a query with the key also matches the values.
    private static readonly Dictionary<string, string[]> _synonyms = new(StringComparer.OrdinalIgnoreCase)
    {
        ["run"] = ["trigger", "occurrence", "execution"],
        ["start"] = ["trigger"],
        ["execution"] = ["occurrence"],
        ["error"] = ["failure", "failures", "logs"],
        ["fail"] = ["failure", "failures"],
        ["schedule"] = ["cron", "reschedule", "calendar"],
        ["holiday"] = ["calendar", "exclusion"],
        ["pause"] = ["active"],
        ["disable"] = ["active", "auto_disable"],
        ["enable"] = ["active"],
        ["stop"] = ["cancel", "active"],
        ["key"] = ["kv"],
        ["value"] = ["kv"],
        ["store"] = ["kv"],
        ["limit"] = ["rate_limit", "concurrency", "limits"],
        ["memory"] = ["resource"],
        ["cpu"] = ["resource"],
        ["disk"] = ["resource", "database"],
        ["alert"] = ["notification"],
        ["notify"] = ["notification"],
        ["webhook"] = ["trigger"],
        ["form"] = ["app"],
        ["page"] = ["app"],
        ["git"] = ["git_sync", "git_pull"],
        ["export"] = ["import"],
        ["brand"] = ["branding"],
        ["logo"] = ["branding"],
        ["user"] = ["permissions", "activity"],
        ["audit"] = ["activity"],
        ["queue"] = ["queue_stats", "queue_info"],
    };

    /// <summary>
    /// The tool that finds the others. Its description names all of them, so the model knows what exists without their
    /// schemas.
    /// </summary>
    /// <param name="others">Tools that are not in the core set.</param>
    public static AssistantTool Finder(IEnumerable<AssistantTool> others)
    {
        var description = new StringBuilder("""
            Makes more tools available. You start with tools to read jobs, workflows, runs, failures, workers and logs, the documentation and your memories; every other tool, including all that change something, is loaded with this one first. Pass the exact names you need, or words for what you want to do. The tools found are described in the result and can be called from your next step on, for the rest of the conversation.

            Tools you can load:
            """);

        description.AppendLine();
        description.AppendJoin(", ", others.Select(t => t.Name).Order(StringComparer.Ordinal));

        const string schema = """
            {"type":"object","properties":{"names":{"type":"array","items":{"type":"string"},"description":"Exact names of tools to load."},"query":{"type":"string","description":"Words for what you want to do, when you do not know the names."}}}
            """;

        return new AssistantTool(FindTool, description.ToString(), schema, true);
    }

    /// <summary>
    /// The tools of a model call: the core set, what the conversation has loaded and <see cref="FindTool"/>, ordered by
    /// name so the same set is always sent the same way.
    /// </summary>
    /// <param name="all">Every tool there is.</param>
    /// <param name="loaded">Names the conversation has loaded.</param>
    public static List<AssistantTool> ForCall(IReadOnlyCollection<AssistantTool> all, IEnumerable<string> loaded)
    {
        var names = new HashSet<string>(loaded ?? [], StringComparer.Ordinal);
        var others = all.Where(t => !Core.Contains(t.Name)).ToList();

        return [.. all.Where(t => Core.Contains(t.Name) || names.Contains(t.Name)).Append(Finder(others)).OrderBy(t => t.Name, StringComparer.Ordinal)];
    }

    /// <summary>
    /// Finds tools by exact name or by the words of a query, best first.
    /// </summary>
    public static List<AssistantTool> Search(IReadOnlyCollection<AssistantTool> all, IEnumerable<string> names, string query, int max = MaxFound)
    {
        var found = new List<AssistantTool>();
        var byName = all.ToDictionary(t => t.Name, StringComparer.Ordinal);

        foreach (var name in names ?? [])
            if (name != null && byName.TryGetValue(name.Trim(), out var tool) && !found.Contains(tool))
                found.Add(tool);

        var words = Words(query);

        if (words.Count > 0)
        {
            var scored = all.Where(t => !found.Contains(t) && t.Name != FindTool)
                            .Select(t => (Tool: t, Score: Score(t, words)))
                            .Where(s => s.Score > 0)
                            .OrderByDescending(s => s.Score)
                            .ThenBy(s => s.Tool.Name, StringComparer.Ordinal);

            found.AddRange(scored.Select(s => s.Tool));
        }

        return [.. found.Take(Math.Max(1, max))];
    }

    /// <summary>
    /// What <see cref="FindTool"/> answers: each tool found with what it does and its arguments.
    /// </summary>
    public static string Describe(IReadOnlyList<AssistantTool> found, IEnumerable<string> missing)
    {
        var unknown = (missing ?? []).Where(m => !string.IsNullOrWhiteSpace(m)).ToList();

        if (found.Count == 0)
            return unknown.Count > 0 ? $"No tool is called {string.Join(", ", unknown)}. Pick names from the list in this tool's description." : "No tool matches. Pick names from the list in this tool's description.";

        var text = new StringBuilder($"These tools can be called from your next step on:{Environment.NewLine}");

        foreach (var tool in found)
            text.Append($"{Environment.NewLine}- {tool.Name}{(tool.IsReadOnly ? string.Empty : " (changes something)")}: {FirstParagraph(tool.Description)}{Environment.NewLine}  arguments: {Arguments(tool.InputSchema)}");

        if (unknown.Count > 0)
            text.Append($"{Environment.NewLine}{Environment.NewLine}No tool is called {string.Join(", ", unknown)}.");

        return text.ToString();
    }

    /// <summary>The names of a <see cref="FindTool"/> call's arguments that are not tools.</summary>
    public static List<string> Missing(IReadOnlyCollection<AssistantTool> all, IEnumerable<string> names)
        => [.. (names ?? []).Where(n => !string.IsNullOrWhiteSpace(n) && !all.Any(t => t.Name == n.Trim())).Select(n => n.Trim())];

    /// <summary>Reads the arguments of a <see cref="FindTool"/> call.</summary>
    public static (List<string> Names, string Query) ReadArguments(string arguments)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
            var root = document.RootElement;
            var names = root.TryGetProperty("names", out var list) && list.ValueKind == JsonValueKind.Array
                ? [.. list.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString())]
                : new List<string>();
            var query = root.TryGetProperty("query", out var q) && q.ValueKind == JsonValueKind.String ? q.GetString() : null;

            return (names, query);
        }
        catch (JsonException)
        {
            return ([], null);
        }
    }

    /// <summary>Stored form of the loaded tools of a conversation.</summary>
    public static string Join(IEnumerable<string> names) => string.Join(',', names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    /// <summary>Loaded tools from their stored form.</summary>
    public static List<string> Split(string stored) => [.. (stored ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static int Score(AssistantTool tool, List<string> words)
    {
        var name = tool.Name.Replace('_', ' ');
        var description = tool.Description ?? string.Empty;
        var score = 0;

        foreach (var word in words)
        {
            var terms = _synonyms.TryGetValue(word, out var more) ? [word, .. more] : new[] { word };

            if (terms.Any(t => name.Contains(t.Replace('_', ' '), StringComparison.OrdinalIgnoreCase)))
                score += 3;
            else if (terms.Any(t => description.Contains(t, StringComparison.OrdinalIgnoreCase)))
                score += 1;
        }

        return score;
    }

    private static List<string> Words(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        var words = query.Split([' ', ',', '.', ';', ':', '/', '-', '?', '!', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                         .Where(w => w.Length > 2)
                         .Select(w => w.ToLowerInvariant())
                         .Select(w => w.Length > 4 && w.EndsWith('s') ? w[..^1] : w)
                         .Distinct()
                         .ToList();

        return words;
    }

    private static string FirstParagraph(string description)
    {
        var text = (description ?? string.Empty).Trim();
        var end = text.IndexOf("\n\n", StringComparison.Ordinal);

        text = end > 0 ? text[..end] : text;

        return text.Length > 600 ? $"{text[..600]}..." : text;
    }

    // The argument names and their types, short: the full schema comes with the tool on the next call.
    private static string Arguments(string schema)
    {
        try
        {
            using var document = JsonDocument.Parse(schema ?? "{}");

            if (!document.RootElement.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object)
                return "none";

            var required = document.RootElement.TryGetProperty("required", out var list) && list.ValueKind == JsonValueKind.Array
                ? list.EnumerateArray().Select(e => e.GetString()).ToHashSet()
                : [];

            var parts = properties.EnumerateObject()
                                  .Select(p => $"{p.Name}{(required.Contains(p.Name) ? string.Empty : "?")}")
                                  .ToList();

            return parts.Count == 0 ? "none" : string.Join(", ", parts);
        }
        catch (JsonException)
        {
            return "see the tool";
        }
    }
}
