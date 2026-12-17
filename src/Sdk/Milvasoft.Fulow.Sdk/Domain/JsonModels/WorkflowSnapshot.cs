using Milvasoft.Fulow.Sdk.Domain.Enums;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Milvasoft.Fulow.Sdk.Domain.JsonModels;

/// <summary>
/// Represents a snapshot of a workflow definition, including its properties and steps, used for serialization and transfer.
/// </summary>
public class WorkflowSnapshot
{
    public Guid Id { get; set; }
    public string Name { get; set; }
    public string Description { get; set; }
    public string Tags { get; set; }
    public bool IsActive { get; set; }
    public WorkflowFailureStrategy FailureStrategy { get; set; }
    public int MaxStepRetries { get; set; }
    public int MaxRetryAfter { get; set; }
    public int? TimeoutSeconds { get; set; }
    public int Version { get; set; }
    public string CronExpression { get; set; }
    public string TimeZoneId { get; set; }
    public WorkflowOverlapPolicy OverlapPolicy { get; set; }
    public int? MaxConcurrentRuns { get; set; }
    public int? DeadlineSeconds { get; set; }
    public DateTime? LastScheduledRunAt { get; set; }
    public DateTime? CreationDate { get; set; }
    public string CreatorUserName { get; set; }
    public DateTime? LastModificationDate { get; set; }
    public string LastModifierUserName { get; set; }

    /// <summary>
    /// Version of the shape of the steps and edges. See <see cref="WorkflowDefinition.CurrentSchemaVersion"/>.
    /// </summary>
    public int SchemaVersion { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonObject InputSchema { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonArray Notes { get; set; }

    public List<WorkflowStepSnapshot> Steps { get; set; }
    public List<WorkflowEdgeSnapshot> Edges { get; set; }
}

/// <summary>
/// Represents a snapshot of a workflow definition, including its properties and steps, used for serialization and transfer.
/// </summary>
public class WorkflowStepSnapshot
{
    /// <summary>
    /// Id of step.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Name expressions use for this step.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string Key { get; set; }

    /// <summary>
    /// Parent workflow ID.
    /// </summary>
    public Guid WorkflowId { get; set; }

    /// <summary>
    /// The scheduled job this step executes.
    /// </summary>
    public WorkflowNodeType NodeType { get; set; }

    /// <summary>
    /// The scheduled job this step executes.
    /// </summary>
    public Guid? JobId { get; set; }

    /// <summary>
    /// Job version for this step (for reference, not necessarily unique). Used for visualization and debugging.
    /// </summary>
    public int JobVersion { get; set; }

    /// <summary>
    /// Job name for this step (for reference, not necessarily unique). Used for visualization and debugging.
    /// </summary>
    public string JobName { get; set; }

    /// <summary>
    /// User-friendly label for this step (e.g., "Extract Data", "Send Notification").
    /// </summary>
    public string StepName { get; set; }

    /// <summary>
    /// Sort order / visual ordering hint for the step.
    /// </summary>
    public int Order { get; set; }

    /// <summary>
    /// Node configuration.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonObject Config { get; set; }

    /// <summary>
    /// Job data of the step, with expressions.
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
    /// Version 1 only. Upgraded to <see cref="Config"/> on read.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string NodeConfigJson { get; set; }

    /// <summary>
    /// Version 1 only. See <see cref="WorkflowStepDefinition.DataMappings"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string DataMappings { get; set; }

    /// <summary>
    /// Delay in seconds before executing this step after dependencies complete.
    /// 0 means execute immediately.
    /// </summary>
    public int DelaySeconds { get; set; } = 0;

    /// <summary>
    /// Turned off for now: the step does not run, is marked skipped, and the run goes on past it as if it had succeeded.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Disabled { get; set; }

    /// <summary>
    /// Version 1 only. See <see cref="WorkflowStepDefinition.DataMappings"/>.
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
/// Represents a snapshot of a workflow edge.
/// </summary>
public class WorkflowEdgeSnapshot
{
    public Guid Id { get; set; }
    public Guid WorkflowId { get; set; }
    public Guid SourceStepId { get; set; }
    public Guid TargetStepId { get; set; }
    public string SourcePort { get; set; }
    public string TargetPort { get; set; }
    public string Label { get; set; }
    public int Order { get; set; }
    public string EdgeConfigJson { get; set; }
}