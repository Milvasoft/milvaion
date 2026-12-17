using Fulow.Application.Interfaces.Ai;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Fulow.Application.Features.Ai.Assistant;

/// <summary>
/// Tools that act in the user's browser rather than on data: the interface carries them out when the assistant's answer
/// arrives. They change nothing on the server, so they run without a confirmation.
/// </summary>
public static partial class AssistantUiTools
{
    /// <summary>Name of the tool that opens a page.</summary>
    public const string OpenPage = "open_page";

    /// <summary>Name of the tool that shows data as a table, a chart or values.</summary>
    public const string ShowResult = "show_result";

    /// <summary>A result to show: how, under which title, read by which tool with which arguments.</summary>
    public sealed record Result(string Kind, string Title, string Tool, string Arguments, string Path, string XField, IReadOnlyList<string> YFields, string ChartType);

    /// <summary>The tool that shows data in the conversation, the same way an app does; the user can pin it to an app.</summary>
    public static AssistantTool ShowResultTool { get; } = new(ShowResult,
        "Shows data to the user as a table, a chart or a list of values, drawn like an app component, instead of writing it out. "
        + $"The data is read now by one of the read-only tools {string.Join(", ", Fulow.Application.Features.Apps.AppToolSources.Allowed.Order(StringComparer.Ordinal))} with the arguments you give; "
        + "the user can pin the result to an app, where it stays live. Use it when the answer is a list of rows or numbers over time. "
        + "path picks the rows out of the tool's answer (a dot path such as items or data.jobs); for a chart, xField names the labels and yFields the values.",
        """{"type":"object","properties":{"kind":{"type":"string","enum":["table","chart","kv"]},"title":{"type":"string"},"tool":{"type":"string"},"arguments":{"type":"object"},"path":{"type":"string"},"chartType":{"type":"string","enum":["bar","line","pie"]},"xField":{"type":"string"},"yFields":{"type":"array","items":{"type":"string"}}},"required":["kind","title","tool"]}""", true);

    /// <summary>The result a <see cref="ShowResult"/> call asks for, or the reason it cannot be shown.</summary>
    public static (Result Result, string Error) ReadResult(string arguments)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
            var root = document.RootElement;

            string Text(string name) => root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString().Trim() : null;

            var kind = Text("kind");
            var tool = Text("tool");

            if (kind is not ("table" or "chart" or "kv"))
                return (null, "kind is table, chart or kv.");

            if (tool == null || !Fulow.Application.Features.Apps.AppToolSources.Allowed.Contains(tool))
                return (null, $"tool is one of {string.Join(", ", Fulow.Application.Features.Apps.AppToolSources.Allowed.Order(StringComparer.Ordinal))}.");

            var args = root.TryGetProperty("arguments", out var a) && a.ValueKind == JsonValueKind.Object ? a.GetRawText() : "{}";

            if (args.Length > Fulow.Application.Features.Apps.AppToolSources.MaxArgumentsLength)
                return (null, "The arguments are too long.");

            var yFields = root.TryGetProperty("yFields", out var y) && y.ValueKind == JsonValueKind.Array
                ? y.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString()).Where(s => !string.IsNullOrWhiteSpace(s)).Take(6).ToList()
                : [];

            var title = Text("title") ?? tool;
            var chartType = Text("chartType");

            return (new Result(kind, title.Length > 120 ? title[..120] : title, tool, args, Text("path"), Text("xField"), yFields, chartType is "bar" or "line" or "pie" ? chartType : null), null);
        }
        catch (JsonException)
        {
            return (null, "The arguments are not JSON.");
        }
    }

    /// <summary>Longest path.</summary>
    public const int MaxPathLength = 300;

    /// <summary>The tool that opens a page of the interface.</summary>
    public static AssistantTool OpenPageTool { get; } = new(OpenPage, """
        Opens a page of the Fulow interface for the user, in this browser tab. Use it when the user asks to go somewhere, to see or edit something, or when showing the page answers better than text. It changes no data. Paths: /jobs, /jobs/<id>, /occurrences/<id>, /failed-executions, /failed-executions/<id>, /workers, /workers/<id>, /workflows, /workflows/<id>, /workflows/<id>/builder, /workflows/<id>/runs/<runId>, /workflow-runs/<runId>, /apps, /apps/<id>, /approvals, /reports, /ai-usage, /assistant, /settings/<section> (ai-connections, ai-budgets, ai-memory, knowledge-bases, secrets, notification-channels, alert-rules, kv-store, api-keys, users, roles). A query string filters list pages where they support it, for example /failed-executions?jobId=<id>.
        """, """{"type":"object","properties":{"path":{"type":"string","description":"The path, starting with /."}},"required":["path"]}""", true);

    /// <summary>
    /// The path of an <see cref="OpenPage"/> call when it is a path inside the interface; null otherwise. Nothing that could
    /// leave the application (another host, a scheme, a protocol-relative address) or climb out of it passes.
    /// </summary>
    public static string ReadPath(string arguments)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);

            return document.RootElement.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String ? CleanPath(path.GetString()) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The path when it is a safe path inside the interface; null otherwise.</summary>
    public static string CleanPath(string path)
    {
        path = path?.Trim();

        if (string.IsNullOrEmpty(path) || path.Length > MaxPathLength || !path.StartsWith('/') || path.StartsWith("//", StringComparison.Ordinal) || path.Contains('\\') || path.Contains("..", StringComparison.Ordinal))
            return null;

        return SafePath().IsMatch(path) ? path : null;
    }

    [GeneratedRegex(@"^/[A-Za-z0-9\-._~/]*(\?[A-Za-z0-9\-._~=&%+]*)?$")]
    private static partial Regex SafePath();
}
