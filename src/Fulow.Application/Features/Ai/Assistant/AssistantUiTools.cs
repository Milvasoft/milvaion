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
