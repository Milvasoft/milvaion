using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;

/// <summary>
/// The end of a job occurrence or a workflow run, as a flow trigger sees it.
/// </summary>
/// <param name="SourceType"><c>job</c> or <c>workflow</c>.</param>
/// <param name="SourceId">Id of the job or workflow.</param>
/// <param name="SourceName">Its name.</param>
/// <param name="ExecutionId">Id of the occurrence or run.</param>
/// <param name="Status">Status it ended with.</param>
/// <param name="State">What that status counts as: success, failure, timeout, cancelled or partial.</param>
/// <param name="Result">What it returned: JSON or other text.</param>
/// <param name="Error">Why it failed.</param>
/// <param name="StartTime">When it started.</param>
/// <param name="EndTime">When it ended.</param>
/// <param name="DurationMs">How long it took.</param>
/// <param name="Depth">How many flow triggers led to it.</param>
/// <param name="ProjectId">Its project.</param>
public sealed record FlowEnd(string SourceType,
                             Guid SourceId,
                             string SourceName,
                             Guid ExecutionId,
                             string Status,
                             string State,
                             JsonNode Result,
                             string Error,
                             DateTime? StartTime,
                             DateTime? EndTime,
                             long? DurationMs,
                             int Depth,
                             int ProjectId);

/// <summary>
/// What flow triggers decide about the end of a job or workflow.
/// </summary>
public static class FlowTriggerEvents
{
    /// <summary>
    /// How many flow triggers may follow each other by default: a run that this many led to starts none.
    /// </summary>
    public const int DefaultMaxDepth = 5;

    /// <summary>
    /// What the error of a run that took too long starts with.
    /// </summary>
    public const string RunTimeoutError = "Workflow timed out";

    /// <summary>
    /// What an occurrence's status counts as; null for statuses that are not an end (or a skipped step).
    /// </summary>
    public static string StateOf(JobOccurrenceStatus status) => status switch
    {
        JobOccurrenceStatus.Completed => "success",
        JobOccurrenceStatus.Failed or JobOccurrenceStatus.Unknown => "failure",
        JobOccurrenceStatus.TimedOut => "timeout",
        JobOccurrenceStatus.Cancelled => "cancelled",
        _ => null,
    };

    /// <summary>
    /// What a run's status counts as; null while it is not over. A run cancelled for its timeout counts as timeout.
    /// </summary>
    public static string StateOf(WorkflowStatus status, string error) => status switch
    {
        WorkflowStatus.Completed => "success",
        WorkflowStatus.PartiallyCompleted => "partial",
        WorkflowStatus.Failed => "failure",
        WorkflowStatus.Cancelled when error?.StartsWith(RunTimeoutError, StringComparison.Ordinal) == true => "timeout",
        WorkflowStatus.Cancelled => "cancelled",
        _ => null,
    };

    /// <summary>
    /// Whether the end is one the trigger waits for. The condition is checked separately, on the event.
    /// </summary>
    public static bool Matches(FlowTriggerConfig config, FlowEnd end)
        => end.State != null
           && config.SourceId == end.SourceId
           && string.Equals(config.SourceType, end.SourceType, StringComparison.Ordinal)
           && (config.States.Count == 0 || config.States.Contains(end.State));

    /// <summary>
    /// Why a run must not start for the end, or null when it may: a trigger never starts its own workflow from its end,
    /// and a chain of flow triggers stops at <paramref name="maxDepth"/>.
    /// </summary>
    /// <param name="end">The end.</param>
    /// <param name="targetWorkflowId">The workflow the trigger would start.</param>
    /// <param name="maxDepth">Most flow triggers that may follow each other.</param>
    public static string Refusal(FlowEnd end, Guid targetWorkflowId, int maxDepth)
    {
        if (end.SourceType == "workflow" && end.SourceId == targetWorkflowId)
            return "A workflow does not start itself when it ends.";

        if (end.Depth >= maxDepth)
            return $"Not started: {end.Depth} flow triggers already led to this {end.SourceType}, and at most {maxDepth} may follow each other.";

        return null;
    }

    /// <summary>
    /// The key that makes each end start at most one run.
    /// </summary>
    public static string KeyOf(FlowEnd end) => $"flow:{end.ExecutionId:N}:{end.State}";

    /// <summary>
    /// The event the condition and the input template read.
    /// </summary>
    public static JsonObject ToEvent(FlowEnd end)
    {
        var @event = new JsonObject
        {
            ["source"] = new JsonObject { ["type"] = end.SourceType, ["id"] = end.SourceId.ToString(), ["name"] = end.SourceName },
            [end.SourceType == "job" ? "occurrenceId" : "runId"] = end.ExecutionId.ToString(),
            ["status"] = end.Status,
            ["state"] = end.State,
            ["result"] = end.Result?.DeepClone(),
            ["error"] = end.Error,
            ["startTime"] = end.StartTime,
            ["endTime"] = end.EndTime,
            ["durationMs"] = end.DurationMs,
            ["depth"] = end.Depth,
        };

        return @event;
    }

    /// <summary>
    /// A result as JSON when it is JSON, as text otherwise.
    /// </summary>
    public static JsonNode ParseResult(string result)
    {
        if (string.IsNullOrWhiteSpace(result))
            return null;

        try
        {
            return JsonNode.Parse(result);
        }
        catch (JsonException)
        {
            return JsonValue.Create(result);
        }
    }
}
