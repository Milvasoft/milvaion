namespace Fulow.Application.Interfaces.Ai;

/// <summary>
/// The tools of the MCP server, run in process as the caller of the current request.
/// </summary>
public interface IAssistantTools
{
    /// <summary>
    /// Every tool. Whether one is read-only comes from its code and from nothing else.
    /// </summary>
    IReadOnlyList<AssistantTool> Tools { get; }

    /// <summary>
    /// <see cref="Tools"/> and the workflows of the current project that are tools.
    /// </summary>
    Task<IReadOnlyList<AssistantTool>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Runs a tool with the permissions and the project of the current request.
    /// </summary>
    /// <param name="name">Name of the tool.</param>
    /// <param name="arguments">Arguments, a JSON object.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<AssistantToolResult> InvokeAsync(string name, string arguments, CancellationToken cancellationToken = default);
}

/// <summary>
/// A tool.
/// </summary>
/// <param name="Name">Name.</param>
/// <param name="Description">What it does.</param>
/// <param name="InputSchema">JSON Schema of its arguments.</param>
/// <param name="IsReadOnly">Whether it runs without a confirmation.</param>
/// <param name="IsDestructive">Whether what it changes cannot be undone (deleting); such calls wait for the user unless every change may run at once.</param>
public record AssistantTool(string Name, string Description, string InputSchema, bool IsReadOnly, bool IsDestructive = false);

/// <summary>
/// What a tool answered.
/// </summary>
/// <param name="Content">The result or the error, as text.</param>
/// <param name="IsError">Whether it failed or was refused.</param>
public record AssistantToolResult(string Content, bool IsError);
