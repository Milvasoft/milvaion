using Milvasoft.Fulow.Sdk.Domain.Enums;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Milvasoft.Fulow.Sdk.Domain.JsonModels;

/// <summary>
/// Workflow definition containing steps and edges as JSONB.
/// Stored as a single JSON object in the Workflow table for atomic updates.
/// </summary>
public class WorkflowDefinition
{
    /// <summary>
    /// Version of this shape. A stored definition without it is version 1 and is upgraded when it is read.
    /// </summary>
    public const int CurrentSchemaVersion = 2;

    /// <summary>
    /// Version of the shape this definition is in. See <see cref="CurrentSchemaVersion"/>.
    /// </summary>
    public int SchemaVersion { get; set; }

    /// <summary>
    /// JSON Schema of the run input (optional).
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonObject InputSchema { get; set; }

    /// <summary>
    /// Notes on the canvas. The engine does not read them.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonArray Notes { get; set; }

    /// <summary>
    /// Workflow steps (DAG nodes).
    /// </summary>
    public List<WorkflowStepDefinition> Steps { get; set; } = [];

    /// <summary>
    /// Workflow edges (DAG connections).
    /// </summary>
    public List<WorkflowEdgeDefinition> Edges { get; set; } = [];
}

/// <summary>
/// Represents a single step (node) in a workflow DAG (DTO, not entity).
/// </summary>
public class WorkflowStepDefinition
{
    /// <summary>
    /// Step ID (GUID).
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Name expressions use for this step. Unique in the workflow.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Key { get; set; }

    /// <summary>
    /// Node type (Task, Condition, Merge).
    /// </summary>
    public WorkflowNodeType NodeType { get; set; } = WorkflowNodeType.Task;

    /// <summary>
    /// The scheduled job this step executes (required for Task nodes).
    /// </summary>
    public Guid? JobId { get; set; }

    /// <summary>
    /// User-friendly label for this step.
    /// </summary>
    public string StepName { get; set; }

    /// <summary>
    /// Sort order / visual ordering hint.
    /// </summary>
    public int Order { get; set; }

    /// <summary>
    /// Node configuration; its shape depends on <see cref="NodeType"/>. Texts in it may hold expressions.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonObject Config { get; set; }

    /// <summary>
    /// Job data of a Task step, merged over the job's own data. Texts in it may hold expressions.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonNode Input { get; set; }

    /// <summary>
    /// How a Task step is retried and how long it may run. Null uses the workflow's retries and the job's time limit.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkflowStepPolicy Policy { get; set; }

    /// <summary>
    /// Task steps: the project's rate limits each dispatch of the step spends from, on top of the job's own. A step whose
    /// limit is full waits queued until the window frees; every retry spends again. Null spends none.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<RateLimitUse> RateLimits { get; set; }

    /// <summary>
    /// Version 1 only: node configuration. Upgraded to <see cref="Config"/> on read.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string NodeConfigJson { get; set; }

    /// <summary>
    /// Version 1 only: { "sourceStepId:jsonPath": "targetJsonPath" }. <see cref="Input"/> shows it as expressions, but until
    /// the input is edited the step runs with this, so that an upgraded workflow behaves as it did.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string DataMappings { get; set; }

    /// <summary>
    /// Delay in seconds before executing this step.
    /// </summary>
    public int DelaySeconds { get; set; } = 0;

    /// <summary>
    /// Turned off for now: the step does not run, is marked skipped, and the run goes on past it as if it had succeeded.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Disabled { get; set; }

    /// <summary>
    /// Version 1 only: override job data for this step (JSON). Kept like <see cref="DataMappings"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string JobDataOverride { get; set; }

    /// <summary>
    /// X coordinate for DAG visualization.
    /// </summary>
    public double? PositionX { get; set; }

    /// <summary>
    /// Y coordinate for DAG visualization.
    /// </summary>
    public double? PositionY { get; set; }
}

/// <summary>
/// Represents a directional connection between two workflow nodes (DTO, not entity).
/// </summary>
public class WorkflowEdgeDefinition
{
    /// <summary>
    /// Source node ID.
    /// </summary>
    public Guid SourceStepId { get; set; }

    /// <summary>
    /// Target node ID.
    /// </summary>
    public Guid TargetStepId { get; set; }

    /// <summary>
    /// Named output port on the source node (e.g., "true", "false" for Condition nodes).
    /// </summary>
    public string SourcePort { get; set; }

    /// <summary>
    /// Named input port on the target node.
    /// </summary>
    public string TargetPort { get; set; }

    /// <summary>
    /// Optional edge label shown in the UI.
    /// </summary>
    public string Label { get; set; }

    /// <summary>
    /// Sort order / visual ordering hint.
    /// </summary>
    public int Order { get; set; }

    /// <summary>
    /// Optional edge-specific configuration stored as JSON.
    /// </summary>
    public string EdgeConfigJson { get; set; }
}
