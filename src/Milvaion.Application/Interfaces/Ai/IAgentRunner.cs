using Milvaion.Application.Features.Ai.Agents;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Interfaces.Ai;

/// <summary>
/// Runs an agent step.
/// </summary>
/// <remarks>
/// Every iteration must be stored before the next one is asked for: the calls that follow from it are made only then. The run
/// may be broken off anywhere and started again with what was stored. A job or workflow is then started at most once, a tool
/// of an MCP server is called at most once, and a model call that was not stored is made again.
/// </remarks>
public interface IAgentRunner
{
    /// <summary>
    /// Goes on until the agent has answered, has to wait or fails. Returns iterations, and last the outcome.
    /// </summary>
    IAsyncEnumerable<AgentUpdate> RunAsync(AgentRun run, CancellationToken cancellationToken = default);
}

/// <summary>
/// An agent step to run.
/// </summary>
public sealed record AgentRun
{
    /// <summary>Project of the workflow.</summary>
    public int ProjectId { get; init; }

    /// <summary>The workflow.</summary>
    public Guid WorkflowId { get; init; }

    /// <summary>The run of the workflow.</summary>
    public Guid WorkflowRunId { get; init; }

    /// <summary>The step.</summary>
    public Guid WorkflowStepId { get; init; }

    /// <summary>This execution of the step. Stays the same when it is continued or tried again.</summary>
    public Guid StepRunId { get; init; }

    /// <summary>
    /// Whether the workflow run is a test run from the editor. A test run does not read or store the conversation memory
    /// of the step, so that testing a step changes nothing a live run remembers.
    /// </summary>
    public bool IsTest { get; init; }

    /// <summary>Configuration of the step, as it was published.</summary>
    public AgentStepConfig Config { get; init; }

    /// <summary>Input of the step with its expressions evaluated. Data, not instructions.</summary>
    public string Input { get; init; }

    /// <summary>What was stored before.</summary>
    public IReadOnlyList<AgentIteration> Iterations { get; init; } = [];

    /// <summary>Decisions about waiting calls.</summary>
    public IReadOnlyList<AgentDecision> Decisions { get; init; } = [];
}

/// <summary>
/// An iteration to store, or the outcome.
/// </summary>
/// <param name="Iteration">The iteration. Replaces the stored one with the same index.</param>
/// <param name="Outcome">The outcome, on the last update.</param>
public sealed record AgentUpdate(AgentIteration Iteration, AgentOutcome Outcome);

/// <summary>
/// Starts jobs and workflows for agents. Implemented by the workflow engine.
/// </summary>
public interface IAgentWork
{
    /// <summary>
    /// The job or workflow as a tool, or null when the project has none with that id or it cannot be started.
    /// </summary>
    Task<AgentWorkDescription> DescribeAsync(AgentToolKind kind, Guid id, int projectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts it. A second call with the same key starts nothing and answers with the state of the first.
    /// </summary>
    Task<AgentWorkState> StartAsync(AgentWorkRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// The state of what was started with the key, or null when nothing was.
    /// </summary>
    Task<AgentWorkState> GetAsync(Guid key, int projectId, CancellationToken cancellationToken = default);
}

/// <summary>
/// A job or workflow as a tool.
/// </summary>
/// <param name="Description">What it does.</param>
/// <param name="InputSchema">JSON Schema of its input, if it has one.</param>
public sealed record AgentWorkDescription(string Description, JsonObject InputSchema);

/// <summary>
/// A job or workflow to start.
/// </summary>
public sealed record AgentWorkRequest
{
    /// <summary>Identifies the call.</summary>
    public Guid Key { get; init; }

    /// <summary>Job or workflow.</summary>
    public AgentToolKind Kind { get; init; }

    /// <summary>Its id.</summary>
    public Guid Id { get; init; }

    /// <summary>The step it is started for.</summary>
    public AgentRun Run { get; init; }

    /// <summary>
    /// Arguments of the model, a JSON object. Data: never evaluate expressions or secret references in it.
    /// </summary>
    public string Arguments { get; init; }
}

/// <summary>
/// State of a job or workflow.
/// </summary>
/// <param name="IsEnded">Whether it has ended.</param>
/// <param name="IsError">Whether it failed, was cancelled or could not be started.</param>
/// <param name="Result">Its result or error.</param>
public sealed record AgentWorkState(bool IsEnded, bool IsError, string Result);

/// <summary>
/// Calls external MCP servers for agents.
/// </summary>
public interface IAgentMcp
{
    /// <summary>
    /// The tools of the server.
    /// </summary>
    /// <exception cref="AgentMcpException">The server is not allowed or cannot be reached.</exception>
    Task<IReadOnlyList<AgentTool>> ListToolsAsync(AgentToolConfig server, int projectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Calls a tool.
    /// </summary>
    /// <exception cref="AgentMcpException">The server is not allowed or cannot be reached.</exception>
    Task<AssistantToolResult> CallAsync(AgentToolConfig server, string tool, string arguments, int projectId, CancellationToken cancellationToken = default);
}

/// <summary>
/// An MCP server is not allowed or cannot be reached.
/// </summary>
public class AgentMcpException(string message, bool isTransient, Exception innerException = null) : Exception(message, innerException)
{
    /// <summary>Whether another attempt can help.</summary>
    public bool IsTransient { get; } = isTransient;
}
