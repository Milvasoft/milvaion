using Milvaion.Ai;
using System.Security.Cryptography;
using System.Text;

namespace Milvaion.Application.Features.Ai.Agents;

/// <summary>
/// One stored piece of an agent's work. All of them together are its whole state, so a run continues from them on any server.
/// </summary>
public sealed record AgentIteration
{
    /// <summary>Place among the iterations, from 0. A later version with the same index replaces an earlier one.</summary>
    public int Index { get; init; }

    /// <summary>What it is.</summary>
    public AgentIterationKind Kind { get; init; }

    /// <summary>State.</summary>
    public AgentIterationStatus Status { get; init; }

    /// <summary>The tools as they were when the step started, on <see cref="AgentIterationKind.Start"/>.</summary>
    public IReadOnlyList<AgentTool> Tools { get; init; }

    /// <summary>The text of the model.</summary>
    public string Text { get; init; }

    /// <summary>Why the model stopped.</summary>
    public string StopReason { get; init; }

    /// <summary>Model that answered.</summary>
    public string Model { get; init; }

    /// <summary>Calls the model asked for.</summary>
    public IReadOnlyList<Milvaion.Ai.AiToolCall> ToolCalls { get; init; }

    /// <summary>The answer in the provider's own format. Never shown.</summary>
    public AiProviderContent ProviderContent { get; init; }

    /// <summary>Input tokens, estimated when the provider reported none.</summary>
    public long InputTokens { get; init; }

    /// <summary>Output tokens, estimated when the provider reported none.</summary>
    public long OutputTokens { get; init; }

    /// <summary>The model iteration that asked for the call.</summary>
    public int ModelIndex { get; init; }

    /// <summary>Place of the call in that answer.</summary>
    public int Position { get; init; }

    /// <summary>Id the provider gave the call.</summary>
    public string CallId { get; init; }

    /// <summary>Tool, by the name the model sees.</summary>
    public string ToolName { get; init; }

    /// <summary>The arguments, as they are shown and run.</summary>
    public string Arguments { get; init; }

    /// <summary>Binds an approval to this call with these arguments.</summary>
    public string Hash { get; init; }

    /// <summary>Who approved or refused the call.</summary>
    public string DecidedBy { get; init; }

    /// <summary>What the model is told about the call.</summary>
    public string Result { get; init; }

    /// <summary>
    /// The hash of a call.
    /// </summary>
    public static string HashOf(Guid stepRunId, int index, string toolName, string arguments)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{stepRunId:N}\n{index}\n{toolName}\n{arguments}")));
}

/// <summary>
/// What an iteration is.
/// </summary>
public enum AgentIterationKind
{
    /// <summary>The tools were read.</summary>
    Start = 0,

    /// <summary>The model was called.</summary>
    Model = 1,

    /// <summary>A tool was called.</summary>
    Tool = 2
}

/// <summary>
/// State of an iteration.
/// </summary>
public enum AgentIterationStatus
{
    /// <summary>The call waits for an approval.</summary>
    AwaitingApproval = 0,

    /// <summary>The call is being made, or was when the server stopped.</summary>
    Running = 1,

    /// <summary>The job or workflow was started and has not ended.</summary>
    Waiting = 2,

    /// <summary>Done.</summary>
    Done = 3,

    /// <summary>The call failed or was not allowed.</summary>
    Failed = 4,

    /// <summary>The approver refused the call.</summary>
    Refused = 5
}

/// <summary>
/// A tool as the model sees it.
/// </summary>
/// <param name="Name">Name.</param>
/// <param name="Description">What it does. Of an MCP server: written by the server.</param>
/// <param name="InputSchema">JSON Schema of the arguments.</param>
public sealed record AgentTool(string Name, string Description, string InputSchema);

/// <summary>
/// An approver's answer to one call. Whoever passes it on has checked that the person may decide.
/// </summary>
/// <param name="Index">The iteration.</param>
/// <param name="Hash">Hash that was shown with the call. A decision about anything else changes nothing.</param>
/// <param name="Approve">Whether the call may run.</param>
/// <param name="DecidedBy">Who decided.</param>
public sealed record AgentDecision(int Index, string Hash, bool Approve, string DecidedBy);

/// <summary>
/// How a run of the agent ended for now.
/// </summary>
public sealed record AgentOutcome
{
    /// <summary>State.</summary>
    public AgentOutcomeStatus Status { get; init; }

    /// <summary>The answer, when it is completed.</summary>
    public string Text { get; init; }

    /// <summary>Why it failed.</summary>
    public string Error { get; init; }

    /// <summary>Whether running it again can help. Iterations that are stored are not repeated.</summary>
    public bool IsTransient { get; init; }

    /// <summary>Calls that wait for an approval.</summary>
    public IReadOnlyList<int> Approvals { get; init; } = [];

    /// <summary>Calls whose job or workflow has not ended.</summary>
    public IReadOnlyList<int> Work { get; init; } = [];
}

/// <summary>
/// State of an agent.
/// </summary>
public enum AgentOutcomeStatus
{
    /// <summary>It has answered.</summary>
    Completed = 0,

    /// <summary>It waits for approvals, jobs or workflows. Run it again when one of them is decided or has ended.</summary>
    Waiting = 1,

    /// <summary>It failed.</summary>
    Failed = 2
}
