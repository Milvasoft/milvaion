using Milvaion.Application.Dtos.WorkflowDtos;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Interception.Interceptors.Logging;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Milvaion.Application.Features.Workflows.TriggerWorkflow;

/// <summary>
/// Command to trigger a workflow run. Creates a WorkflowRun and dispatches root steps.
/// </summary>
public record TriggerWorkflowCommand : ICommand<TriggerWorkflowResponse>
{
    /// <summary>
    /// Workflow ID to trigger.
    /// </summary>
    public Guid WorkflowId { get; set; }

    /// <summary>
    /// Trigger reason.
    /// </summary>
    public string Reason { get; set; }

    /// <summary>
    /// Per-step job data overrides for this run.
    /// Key is the step ID (<see cref="WorkflowStepDefinition.Id"/>), value is JSON job data.
    /// Takes highest priority — overrides base data, design-time step override, and global job data.
    /// </summary>
    [LogMasked]
    public Dictionary<Guid, string> StepJobData { get; set; }

    /// <summary>
    /// Input of the run. Checked against the workflow's input schema; expressions read it as <c>input</c>.
    /// </summary>
    [LogMasked]
    public JsonNode Input { get; set; }

    /// <summary>
    /// Time (UTC) to start the run at. Null starts it right away. A scheduled run stays Pending until then,
    /// and can be moved with the reschedule endpoint or cancelled like any other run.
    /// </summary>
    public DateTime? ExecuteAt { get; set; }

    /// <summary>
    /// The cron schedule triggers the run. A run that is skipped then still appears in the history.
    /// </summary>
    [JsonIgnore]
    public bool FromSchedule { get; set; }

    /// <summary>
    /// The event trigger that starts the run.
    /// </summary>
    [JsonIgnore]
    public Guid? TriggerId { get; set; }

    /// <summary>
    /// How many flow triggers led to the run.
    /// </summary>
    [JsonIgnore]
    public int TriggerDepth { get; set; }

    /// <summary>
    /// Indicates whether this workflow trigger should be logged as a user activity by <see cref="Utils.Aspects.UserActivityLogAspect.UserActivityLogInterceptor"/>.
    /// </summary>
    [JsonIgnore]
    public bool ShouldLogActivity { get; set; } = true;

    /// <inheritdoc/>
    /// <remarks>Without the input and the job data, which are not for logs.</remarks>
    public override string ToString() => $"{nameof(TriggerWorkflowCommand)} {{ WorkflowId = {WorkflowId} }}";
}
