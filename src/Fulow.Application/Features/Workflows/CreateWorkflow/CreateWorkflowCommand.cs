using Milvasoft.Components.CQRS.Command;
using System.Text.Json.Nodes;

namespace Fulow.Application.Features.Workflows.CreateWorkflow;

/// <summary>
/// Command to create a new workflow with its steps (DAG definition).
/// </summary>
public record CreateWorkflowCommand : ICommand<Guid>
{
    /// <summary>
    /// Display name of the workflow.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// Description of the workflow.
    /// </summary>
    public string Description { get; set; }

    /// <summary>
    /// Tags for categorization.
    /// </summary>
    public string Tags { get; set; }

    /// <summary>
    /// Whether this workflow is active.
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Failure handling strategy.
    /// </summary>
    public WorkflowFailureStrategy FailureStrategy { get; set; } = WorkflowFailureStrategy.StopOnFirstFailure;

    /// <summary>
    /// Maximum retries for failed steps.
    /// </summary>
    public int MaxStepRetries { get; set; } = 0;

    /// <summary>
    /// Maximum reruns of a step at the time its job asked for (retry-after), per step and run. Not counted against <see cref="MaxStepRetries"/>.
    /// </summary>
    public int MaxRetryAfter { get; set; } = 10;

    /// <summary>
    /// Timeout in seconds for entire workflow.
    /// </summary>
    public int? TimeoutSeconds { get; set; }

    /// <summary>
    /// Cron expression for automatic recurring execution (6-part format: second minute hour day month dayOfWeek).
    /// Null means the workflow is only triggered manually.
    /// </summary>
    public string CronExpression { get; set; }

    /// <summary>
    /// IANA time zone of the cron expression.
    /// </summary>
    public string TimeZoneId { get; set; } = ScheduledJob.DefaultTimeZoneId;

    /// <summary>
    /// What happens to a run that is due while as many runs as allowed are active.
    /// </summary>
    public WorkflowOverlapPolicy OverlapPolicy { get; set; }

    /// <summary>
    /// How many runs may be active at once, with the Skip and Queue policies. Null means one.
    /// </summary>
    public int? MaxConcurrentRuns { get; set; }

    /// <summary>
    /// Expression that splits runs into concurrency groups, for example <c>{{ input.customerId }}</c>. Null for one group.
    /// </summary>
    public string ConcurrencyKey { get; set; }

    /// <summary>
    /// Shared concurrency group of the project. Null for none.
    /// </summary>
    public string ConcurrencyGroup { get; set; }

    /// <summary>
    /// A run that has not finished this many seconds after it was due raises an alert.
    /// </summary>
    public int? DeadlineSeconds { get; set; }

    /// <summary>
    /// Whether AI clients (the MCP server, agents) may start the workflow as a tool.
    /// </summary>
    public bool ExposeAsTool { get; set; }

    /// <summary>
    /// Input of the runs the cron schedule starts. Checked against <see cref="InputSchema"/>.
    /// </summary>
    public JsonNode ScheduleInput { get; set; }

    /// <summary>
    /// Steps to include in this workflow.
    /// </summary>
    public List<CreateWorkflowStepDto> Steps { get; set; } = [];

    /// <summary>
    /// Edges to include in this workflow.
    /// </summary>
    public List<CreateWorkflowEdgeDto> Edges { get; set; } = [];

    /// <summary>
    /// JSON Schema of the run input (optional).
    /// </summary>
    public JsonObject InputSchema { get; set; }

    /// <summary>
    /// Notes on the canvas (optional).
    /// </summary>
    public JsonArray Notes { get; set; }
}

/// <summary>
/// DTO for creating a workflow step.
/// </summary>
public class CreateWorkflowStepDto
{
    /// <summary>
    /// Temporary client-side ID for referencing in DependsOnStepIds.
    /// </summary>
    public string TempId { get; set; }

    /// <summary>
    /// Node type.
    /// </summary>
    public WorkflowNodeType NodeType { get; set; } = WorkflowNodeType.Task;

    /// <summary>
    /// Job ID to execute for task nodes.
    /// </summary>
    public Guid? JobId { get; set; }

    /// <summary>
    /// Step display name.
    /// </summary>
    public string StepName { get; set; }

    /// <summary>
    /// Sort order.
    /// </summary>
    public int Order { get; set; }

    /// <summary>
    /// Name expressions use for this step: 1 to 50 lowercase letters, digits and underscores, starting with a letter,
    /// unique in the workflow. A new step without one gets one made from its name.
    /// </summary>
    public string Key { get; set; }

    /// <summary>
    /// Node configuration; its shape depends on <see cref="NodeType"/>. Condition: { "expression": "{{ ... }}" }.
    /// Switch: { "cases": [ { "port": "name", "expression": "{{ ... }}" } ] }. Merge: { "mode": "all", "any" or "count", "count": 2 }.
    /// Delay: { "seconds": 60 } or { "until": "{{ ... }}" }.
    /// </summary>
    public JsonObject Config { get; set; }

    /// <summary>
    /// Task steps: job data merged over the job's own data. Texts in it may hold {{ ... }} expressions.
    /// </summary>
    public JsonNode Input { get; set; }

    /// <summary>
    /// Task steps: how the step is retried and how long it may run.
    /// </summary>
    public WorkflowStepPolicy Policy { get; set; }

    /// <summary>
    /// Task steps: the project's rate limits each dispatch of the step spends from, on top of the job's own. A step whose
    /// limit is full waits queued until the window frees; every retry spends again. Null spends none.
    /// </summary>
    public List<RateLimitUse> RateLimits { get; set; }

    /// <summary>
    /// Delay in seconds.
    /// </summary>
    public int DelaySeconds { get; set; } = 0;

    /// <summary>
    /// Turned off for now: the step does not run and the run goes on past it.
    /// </summary>
    public bool Disabled { get; set; }

    /// <summary>
    /// X position for DAG visualization.
    /// </summary>
    public double? PositionX { get; set; }

    /// <summary>
    /// Y position for DAG visualization.
    /// </summary>
    public double? PositionY { get; set; }
}

/// <summary>
/// DTO for creating a workflow edge.
/// </summary>
public class CreateWorkflowEdgeDto
{
    /// <summary>
    /// Temporary client-side ID for referencing the edge.
    /// </summary>
    public string TempId { get; set; }

    /// <summary>
    /// Temporary ID of the source step.
    /// </summary>
    public string SourceTempId { get; set; }

    /// <summary>
    /// Temporary ID of the target step.
    /// </summary>
    public string TargetTempId { get; set; }

    /// <summary>
    /// Source port identifier for the connection.
    /// </summary>
    public string SourcePort { get; set; }

    /// <summary>
    /// Target port identifier for the connection.
    /// </summary>
    public string TargetPort { get; set; }

    /// <summary>
    /// Display label for the edge.
    /// </summary>
    public string Label { get; set; }

    /// <summary>
    /// Sort order for edge evaluation.
    /// </summary>
    public int Order { get; set; }

    /// <summary>
    /// Edge specific configuration stored as JSON.
    /// </summary>
    public string EdgeConfigJson { get; set; }
}
