using Fulow.Application.Dtos.AiAssistantDtos;
using System.Text;
using System.Text.Json;

namespace Fulow.Application.Features.Ai.Assistant;

/// <summary>
/// A guided tour written live by a model: one step at a time, from the screen the user is on now. Each step points at one
/// element the browser listed; the model cannot point anywhere else. It shows and explains, it never acts.
/// </summary>
public static class AssistantTour
{
    /// <summary>The first line of the instructions; lets a test tell a tour call from the others.</summary>
    public const string Marker = "You guide a user through a web app, one step at a time, on the screen they are on now.";

    /// <summary>Most elements a screen may list.</summary>
    public const int MaxElements = 120;

    /// <summary>Most steps of the history the model reads.</summary>
    public const int MaxSteps = 12;

    /// <summary>The modes: elements with data-tour names, or every visible control.</summary>
    public static IReadOnlyList<string> Modes { get; } = ["tagged", "untagged"];

    /// <summary>The mode, or tagged.</summary>
    public static string Mode(string mode) => mode?.Trim().ToLowerInvariant() == "untagged" ? "untagged" : "tagged";

    private static readonly Lazy<string> _instructions = new(() =>
    {
        using var stream = typeof(AssistantTour).Assembly.GetManifestResourceStream("Fulow.Tour.instructions.txt")
                           ?? throw new InvalidOperationException("The tour instructions are not built in.");
        using var reader = new StreamReader(stream);

        return reader.ReadToEnd().ReplaceLineEndings("\n").Trim();
    });

    /// <summary>
    /// Instructions of a step call: Klavoz's rules, what Fulow is and the map of the dashboard. Written by the dashboard's
    /// <c>npm run klavoz:sync</c> from <c>klavoz.config.json</c> and <c>klavoz.map.json</c>; never edited by hand.
    /// </summary>
    public static string Instructions => _instructions.Value;

    /// <summary>Below this context window (tokens) a model gets the short map.</summary>
    public const int ShortMapBelow = 64_000;

    /// <summary>
    /// Instructions for a model with a small context window: of the map only the pages and settings sections, and the places
    /// whose words the goal has. The whole map would fill such a window on its own.
    /// </summary>
    /// <param name="goal">What the user wants to learn to do.</param>
    /// <param name="contextWindow">The model's context window in tokens.</param>
    public static string InstructionsFor(string goal, int contextWindow)
    {
        if (contextWindow >= ShortMapBelow)
            return Instructions;

        const string open = "<places>\n";
        var start = Instructions.IndexOf(open, StringComparison.Ordinal) + open.Length;
        var end = Instructions.IndexOf("\n</places>", StringComparison.Ordinal);
        var words = (goal ?? "").ToLowerInvariant().Split([' ', '\t', '\n', '.', ',', '?', '!', ':', ';', '\'', '"', '/', '(', ')'], StringSplitOptions.RemoveEmptyEntries)
                                .Where(w => w.Length > 3)
                                .ToHashSet(StringComparer.Ordinal);

        bool IsPage(string place) => place.StartsWith("nav.", StringComparison.Ordinal) || place.StartsWith("settings.", StringComparison.Ordinal) || place.StartsWith("account.", StringComparison.Ordinal);

        var places = Instructions[start..end].Split('\n');
        var matching = places.Where(p => !IsPage(p))
                             .Select(p => (Place: p, Score: words.Count(w => p.Contains(w, StringComparison.OrdinalIgnoreCase))))
                             .Where(p => p.Score > 0)
                             .OrderByDescending(p => p.Score)
                             .Take(15)
                             .Select(p => p.Place);

        return string.Concat(Instructions.AsSpan(0, start), string.Join('\n', places.Where(IsPage).Concat(matching)), Instructions.AsSpan(end));
    }

    /// <summary>The prompt of a step call.</summary>
    public static string Input(AssistantTourNextRequest request, IReadOnlyList<string> elements, string userData)
    {
        var builder = new StringBuilder();
        var screen = request.Screen ?? new();

        builder.Append("<goal>").Append(Cut(request.Goal, 300)).AppendLine("</goal>");
        builder.Append("<screen route=\"").Append(Attribute(screen.Route, 200)).Append("\" title=\"").Append(Attribute(screen.Title, 120)).AppendLine("\">");

        if (!string.IsNullOrWhiteSpace(screen.State))
            builder.Append("state: ").AppendLine(Cut(screen.State, 800));

        foreach (var element in elements)
            builder.AppendLine(element);

        builder.AppendLine("</screen>");

        var unmet = (screen.Unmet ?? []).Where(u => !string.IsNullOrWhiteSpace(u)).Take(10).ToList();

        builder.AppendLine("<unmet>");

        foreach (var item in unmet)
            builder.Append("- ").AppendLine(Cut(item, 160));

        builder.AppendLine("</unmet>");
        builder.AppendLine("<steps>");

        foreach (var (step, index) in (request.Steps ?? []).TakeLast(MaxSteps).Select((s, i) => (s, i + 1)))
            builder.Append(index).Append(". ").Append(Cut(step.Text, 200)).Append(" [target: ").Append(Cut(step.Target, 60) ?? "none").Append("; user: ").Append(Cut(step.Outcome, 20) ?? "unknown").AppendLine("]");

        builder.AppendLine("</steps>");

        if (!string.IsNullOrWhiteSpace(userData))
            builder.AppendLine("<your-data>").AppendLine(userData).AppendLine("</your-data>");

        return builder.ToString();
    }

    /// <summary>The element lines of the prompt, at most <see cref="MaxElements"/>; ids are kept as the browser gave them.</summary>
    public static List<string> Elements(IEnumerable<AssistantTourElementDto> elements)
        => [.. (elements ?? []).Where(e => !string.IsNullOrWhiteSpace(e?.Id) && e.Id.Length <= 10)
                               .DistinctBy(e => e.Id)
                               .Take(MaxElements)
                               .Select(e => $"{e.Id} | {Cut(e.Role, 20) ?? "element"} | {Cut(e.Label, 80) ?? ""}{(string.IsNullOrWhiteSpace(e.Tour) ? "" : $" | tour={Cut(e.Tour, 60)}")}")];

    /// <summary>A step read from the model's answer; null when the answer cannot be used.</summary>
    public sealed record Step(string Target, string Text, string WaitFor, bool Done, bool InventedTarget);

    /// <summary>Reads the model's answer against the ids that were on the screen.</summary>
    public static Step Read(string answer, IReadOnlySet<string> ids)
    {
        if (string.IsNullOrWhiteSpace(answer))
            return null;

        using var document = Parse(answer);

        if (document == null || document.RootElement.ValueKind != JsonValueKind.Object)
            return null;

        var root = document.RootElement;
        var text = root.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()?.Trim() : null;
        var target = root.TryGetProperty("target", out var g) && g.ValueKind == JsonValueKind.String ? g.GetString()?.Trim() : null;
        var waitFor = root.TryGetProperty("waitFor", out var w) && w.ValueKind == JsonValueKind.String ? w.GetString()?.Trim().ToLowerInvariant() : null;
        var done = root.TryGetProperty("done", out var d) && d.ValueKind == JsonValueKind.True;

        if (string.IsNullOrWhiteSpace(text))
            return null;

        // An id that was not on the screen points nowhere: the step is shown without a highlight.
        var invented = !string.IsNullOrEmpty(target) && !ids.Contains(target);

        if (invented || done)
            target = null;

        waitFor = string.IsNullOrEmpty(target) ? "none" : waitFor is "click" or "input" or "route" ? waitFor : "click";

        return new Step(string.IsNullOrEmpty(target) ? null : target, Cut(text, 400), waitFor, done, invented);
    }

    // The JSON object of an answer, also after a sentence that has braces of its own.
    private static JsonDocument Parse(string answer)
    {
        var end = answer.LastIndexOf('}');

        foreach (var start in new[] { answer.IndexOf('{'), answer.IndexOf("{\"target\"", StringComparison.Ordinal) })
        {
            if (start < 0 || end <= start)
                continue;

            try
            {
                return JsonDocument.Parse(answer[start..(end + 1)]);
            }
            catch (JsonException)
            {
                // Try the next start.
            }
        }

        return null;
    }

    private static string Attribute(string value, int length) => Cut(value, length)?.Replace('"', '\'');

    private static string Cut(string value, int length)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        value = value.ReplaceLineEndings(" ").Trim();

        return value.Length > length ? value[..length] : value;
    }
}
