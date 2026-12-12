using Milvasoft.Attributes.Annotations;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Dtos.WorkflowDtos;

/// <summary>
/// Data transfer object for workflow run detail including step run states.
/// </summary>
[Translate]
[ExcludeFromMetadata]
public class WorkflowRunDetailDto : MilvaionBaseDto<Guid>
{
    /// <summary>
    /// Parent workflow ID.
    /// </summary>
    public Guid WorkflowId { get; set; }

    /// <summary>
    /// Workflow name.
    /// </summary>
    public string WorkflowName { get; set; }

    /// <summary>
    /// Workflow version at execution time.
    /// </summary>
    public int WorkflowVersion { get; set; }

    /// <summary>
    /// Correlation ID.
    /// </summary>
    public Guid CorrelationId { get; set; }

    /// <summary>
    /// Status of the workflow run.
    /// </summary>
    public WorkflowStatus Status { get; set; }

    /// <summary>
    /// Start time.
    /// </summary>
    public DateTime? StartTime { get; set; }

    /// <summary>
    /// End time.
    /// </summary>
    public DateTime? EndTime { get; set; }

    /// <summary>
    /// Duration in milliseconds.
    /// </summary>
    public long? DurationMs { get; set; }

    /// <summary>
    /// Trigger reason.
    /// </summary>
    public string TriggerReason { get; set; }

    /// <summary>
    /// Time (UTC) a run triggered for later starts at; null for a run that started right away.
    /// </summary>
    public DateTime? ScheduledAt { get; set; }

    /// <summary>
    /// Input of the run; null when it has none.
    /// </summary>
    public JsonNode Input { get; set; }

    /// <summary>
    /// The run this one repeats.
    /// </summary>
    public Guid? RerunOfRunId { get; set; }

    /// <summary>
    /// A test run from the editor, of the draft.
    /// </summary>
    public bool IsTest { get; set; }

    /// <summary>
    /// The run whose SubWorkflow or ForEach step started this one.
    /// </summary>
    public Guid? ParentRunId { get; set; }

    /// <summary>
    /// The step of <see cref="ParentRunId"/> that started this run.
    /// </summary>
    public Guid? ParentStepId { get; set; }

    /// <summary>
    /// How deep the run is nested: 0 for a run that was not started by a step.
    /// </summary>
    public int Depth { get; set; }

    /// <summary>
    /// Error message.
    /// </summary>
    public string Error { get; set; }

    /// <summary>
    /// Step runs with their current states.
    /// </summary>
    public List<WorkflowStepRunDto> StepRuns { get; set; } = [];

    /// <summary>
    /// Workflow step definitions (for DAG visualization).
    /// </summary>
    public List<WorkflowStepDto> Steps { get; set; } = [];

    /// <summary>
    /// Workflow edges (for DAG visualization).
    /// </summary>
    public List<WorkflowEdgeDto> Edges { get; set; } = [];

    /// <summary>
    /// Notes on the canvas of the run's version.
    /// </summary>
    public JsonArray Notes { get; set; }
}

/// <summary>
/// DTO for a workflow step run.
/// </summary>
public class WorkflowStepRunDto
{
    /// <summary>
    /// Step run ID.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Step definition ID.
    /// </summary>
    public Guid WorkflowStepId { get; set; }

    /// <summary>
    /// Step name.
    /// </summary>
    public string StepName { get; set; }

    /// <summary>
    /// Sort order of the step within the workflow.
    /// </summary>
    public int Order { get; set; }

    /// <summary>
    /// Job ID.
    /// </summary>
    public Guid JobId { get; set; }

    /// <summary>
    /// Job display name.
    /// </summary>
    public string JobDisplayName { get; set; }

    /// <summary>
    /// Occurrence ID (if dispatched).
    /// </summary>
    public Guid? OccurrenceId { get; set; }

    /// <summary>
    /// Step run status.
    /// </summary>
    public WorkflowStepStatus Status { get; set; }

    /// <summary>
    /// Output data from the step.
    /// </summary>
    public string OutputData { get; set; }

    /// <summary>
    /// Error message.
    /// </summary>
    public string Error { get; set; }

    /// <summary>
    /// Start time.
    /// </summary>
    public DateTime? StartTime { get; set; }

    /// <summary>
    /// End time.
    /// </summary>
    public DateTime? EndTime { get; set; }

    /// <summary>
    /// Duration in milliseconds.
    /// </summary>
    public long? DurationMs { get; set; }

    /// <summary>
    /// Retry count.
    /// </summary>
    public int RetryCount { get; set; }

    /// <summary>
    /// Output port a node without a job (Condition, Switch, Merge, Delay) took. Such a node has no occurrence.
    /// </summary>
    public string Port { get; set; }

    /// <summary>
    /// Event a WaitForEvent node waits for, or waited for.
    /// </summary>
    public string EventName { get; set; }

    /// <summary>
    /// Correlation of that event.
    /// </summary>
    public string Correlation { get; set; }

    /// <summary>
    /// When the node continues by itself: the end of a Delay, the timeout of a wait.
    /// </summary>
    public DateTime? WakeAt { get; set; }

    /// <summary>
    /// The run a SubWorkflow step started.
    /// </summary>
    public Guid? ChildRunId { get; set; }

    /// <summary>
    /// What an Approval step asks, as it was sent, and where it went. Null for other steps.
    /// </summary>
    public WorkflowStepApprovalDto Approval { get; set; }

    /// <summary>
    /// The items of a ForEach step, in their order: each ran the workflow once. Empty for other steps.
    /// </summary>
    public List<WorkflowStepIterationDto> Iterations { get; set; } = [];

    /// <summary>
    /// What the agent of an Agent step did: its turns and tool calls. Null for other steps.
    /// </summary>
    public WorkflowAgentStepDto Agent { get; set; }

    /// <summary>
    /// The occurrence whose result this step of a rerun keeps.
    /// </summary>
    public Guid? ReusedFromOccurrenceId { get; set; }

    /// <summary>
    /// Dependencies (step IDs).
    /// </summary>
    public string DependsOnStepIds { get; set; }

    /// <summary>
    /// Condition.
    /// </summary>
    public string Condition { get; set; }

    /// <summary>
    /// Delay seconds.
    /// </summary>
    public int DelaySeconds { get; set; }

    /// <summary>
    /// Turned off for now: the step does not run and the run goes on past it.
    /// </summary>
    public bool Disabled { get; set; }

    /// <summary>
    /// X position for visualization.
    /// </summary>
    public double? PositionX { get; set; }

    /// <summary>
    /// Y position for visualization.
    /// </summary>
    public double? PositionY { get; set; }
}

/// <summary>
/// What an Approval step asks, with its title and message evaluated. Who may answer and the form are in the approvals
/// inbox, for approvers.
/// </summary>
public class WorkflowStepApprovalDto
{
    /// <summary>
    /// Title, evaluated when the step started to wait.
    /// </summary>
    public string Title { get; set; }

    /// <summary>
    /// Message, evaluated when the step started to wait.
    /// </summary>
    public string Message { get; set; }

    /// <summary>
    /// The notification channels it is sent to.
    /// </summary>
    public List<string> Channels { get; set; } = [];

    /// <summary>
    /// The channels that took the message.
    /// </summary>
    public List<WorkflowStepApprovalDeliveryDto> SentTo { get; set; } = [];
}

/// <summary>
/// A channel that took the message of an approval.
/// </summary>
public class WorkflowStepApprovalDeliveryDto
{
    /// <summary>
    /// Name of the channel.
    /// </summary>
    public string Channel { get; set; }

    /// <summary>
    /// The e-mail addresses it went to; null for channels whose address is not shown.
    /// </summary>
    public string Address { get; set; }

    /// <summary>
    /// When, UTC.
    /// </summary>
    public DateTime SentAt { get; set; }
}

/// <summary>
/// An item of a ForEach step.
/// </summary>
public class WorkflowStepIterationDto
{
    /// <summary>
    /// Number of the item, from 1.
    /// </summary>
    public int Iteration { get; set; }

    /// <summary>
    /// Running while its run is active; Completed or Failed when it ended.
    /// </summary>
    public WorkflowStepStatus Status { get; set; }

    /// <summary>
    /// The run of the item; null when it could not start.
    /// </summary>
    public Guid? ChildRunId { get; set; }

    /// <summary>
    /// Why it failed.
    /// </summary>
    public string Error { get; set; }

    /// <summary>
    /// When it started.
    /// </summary>
    public DateTime? StartedAt { get; set; }

    /// <summary>
    /// When it ended.
    /// </summary>
    public DateTime? EndedAt { get; set; }
}

/// <summary>
/// What the agent of an Agent step did.
/// </summary>
public class WorkflowAgentStepDto
{
    /// <summary>
    /// The step run of the step, to decide on its calls with.
    /// </summary>
    public Guid? StepRunId { get; set; }

    /// <summary>
    /// The iterations in order: the tools it read, every model call and every tool call.
    /// </summary>
    public List<WorkflowAgentIterationDto> Iterations { get; set; } = [];

    /// <summary>
    /// Indexes of the tool calls that wait for a decision.
    /// </summary>
    public List<int> AwaitingApproval { get; set; } = [];

    /// <summary>
    /// Tokens of all model calls, in and out.
    /// </summary>
    public long Tokens { get; set; }

    /// <summary>
    /// Builds it from the step run of the step and those of its iterations.
    /// </summary>
    public static WorkflowAgentStepDto Create(WorkflowStepRun head, IEnumerable<WorkflowStepRun> rows)
    {
        var dto = new WorkflowAgentStepDto { StepRunId = head?.Id };

        foreach (var iteration in rows.Select(r => Milvaion.Application.Workflows.WorkflowAgents.ReadIteration(r.Output)).Where(i => i != null))
        {
            dto.Iterations.Add(new WorkflowAgentIterationDto
            {
                Index = iteration.Index,
                Kind = iteration.Kind.ToString(),
                Status = iteration.Status.ToString(),
                Model = iteration.Model,
                Text = iteration.Text,
                StopReason = iteration.StopReason,
                ToolCalls = iteration.ToolCalls?.Select(c => c.Name).ToList(),
                Tools = iteration.Tools?.Select(t => t.Name).ToList(),
                ToolName = iteration.ToolName,
                Arguments = iteration.Arguments,
                Result = iteration.Result,
                DecidedBy = iteration.DecidedBy,
                InputTokens = iteration.InputTokens,
                OutputTokens = iteration.OutputTokens,
            });

            dto.Tokens += iteration.InputTokens + iteration.OutputTokens;

            if (iteration.Status == Milvaion.Application.Features.Ai.Agents.AgentIterationStatus.AwaitingApproval)
                dto.AwaitingApproval.Add(iteration.Index);
        }

        return dto;
    }
}

/// <summary>
/// An iteration of an agent. What the provider returned beyond the text is not shown.
/// </summary>
public class WorkflowAgentIterationDto
{
    /// <summary>Its index.</summary>
    public int Index { get; set; }

    /// <summary>Start (the tools were read), Model or Tool.</summary>
    public string Kind { get; set; }

    /// <summary>AwaitingApproval, Running, Waiting, Done, Failed or Refused.</summary>
    public string Status { get; set; }

    /// <summary>The model of a model call.</summary>
    public string Model { get; set; }

    /// <summary>What the model said.</summary>
    public string Text { get; set; }

    /// <summary>Why the model stopped.</summary>
    public string StopReason { get; set; }

    /// <summary>The tools a model call asked for.</summary>
    public List<string> ToolCalls { get; set; }

    /// <summary>The tools the agent may use, on the first iteration.</summary>
    public List<string> Tools { get; set; }

    /// <summary>The tool of a tool call.</summary>
    public string ToolName { get; set; }

    /// <summary>The arguments of a tool call, as the model gave them.</summary>
    public string Arguments { get; set; }

    /// <summary>The result of a tool call.</summary>
    public string Result { get; set; }

    /// <summary>Who let the call run or refused it.</summary>
    public string DecidedBy { get; set; }

    /// <summary>Tokens in.</summary>
    public long InputTokens { get; set; }

    /// <summary>Tokens out.</summary>
    public long OutputTokens { get; set; }
}
