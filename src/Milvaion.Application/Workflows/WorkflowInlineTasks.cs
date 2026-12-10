using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// What an inline Task step runs: a job type of a worker, picked in the step instead of a job made beforehand.
/// </summary>
/// <param name="WorkerId">Id of the worker.</param>
/// <param name="JobType">Job type on the worker.</param>
/// <param name="RoutingPattern">Routing pattern of the job type, filled in by the server when the workflow is saved.</param>
public sealed record WorkflowInlineTask(string WorkerId, string JobType, string RoutingPattern = null);

/// <summary>
/// Inline Task steps. Such a step has <c>Config.inline = { workerId, jobType }</c>, and its input is the whole job data.
/// Behind it is a job the workflow owns (<see cref="ScheduledJob.OwnerWorkflowId"/>): the step's <c>JobId</c>. The
/// definition, and with it every version, holds what the step runs, so a run uses its version's worker, job type and data
/// even after the step was changed.
/// </summary>
public static class WorkflowInlineTasks
{
    /// <summary>
    /// Name of the inline part of the configuration of a Task step.
    /// </summary>
    public const string ConfigKey = "inline";

    /// <summary>
    /// Longest worker id and job type.
    /// </summary>
    public const int MaxNameLength = 200;

    /// <summary>
    /// Whether a Task step is inline.
    /// </summary>
    public static bool IsInline(JsonObject config) => config?[ConfigKey] is JsonObject;

    /// <summary>
    /// Whether a step is an inline Task step.
    /// </summary>
    public static bool IsInline(WorkflowStepDefinition step) => step?.NodeType == WorkflowNodeType.Task && IsInline(step.Config);

    /// <summary>
    /// What an inline Task step runs; null when it is not inline.
    /// </summary>
    /// <exception cref="FormatException">The inline part is malformed.</exception>
    public static WorkflowInlineTask Read(JsonObject config)
    {
        if (config?[ConfigKey] is not JsonNode node)
            return null;

        if (node is not JsonObject inline)
            throw new FormatException("Config.inline: It must be an object with workerId and jobType.");

        var workerId = ReadName(inline, "workerId");
        var jobType = ReadName(inline, "jobType");
        var routingPattern = inline["routingPattern"] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

        return new WorkflowInlineTask(workerId, jobType, string.IsNullOrWhiteSpace(routingPattern) ? null : routingPattern);
    }

    /// <summary>
    /// Checks the inline part of a Task step's configuration.
    /// </summary>
    /// <exception cref="FormatException">It is malformed.</exception>
    public static void Validate(JsonObject config) => Read(config);

    /// <summary>
    /// Writes what an inline step runs into its configuration, keeping the rest of it.
    /// </summary>
    public static JsonObject Write(JsonObject config, WorkflowInlineTask task)
    {
        var copy = config?.DeepClone() as JsonObject ?? [];
        var inline = new JsonObject { ["workerId"] = task.WorkerId, ["jobType"] = task.JobType };

        if (!string.IsNullOrWhiteSpace(task.RoutingPattern))
            inline["routingPattern"] = task.RoutingPattern;

        copy[ConfigKey] = inline;

        return copy;
    }

    /// <summary>
    /// The configuration without the inline part; null when nothing else is left.
    /// </summary>
    public static JsonObject Remove(JsonObject config)
    {
        if (config == null)
            return null;

        var copy = (JsonObject)config.DeepClone();

        copy.Remove(ConfigKey);

        return copy.Count == 0 ? null : copy;
    }

    /// <summary>
    /// The job as a step of a run dispatches it. For an inline step that is the worker, job type and routing of the
    /// step in the run's version, with no data of the job's own: the step input is all of it.
    /// </summary>
    /// <param name="job">The job behind the step.</param>
    /// <param name="step">The step in the run's version.</param>
    public static ScheduledJob ForDispatch(ScheduledJob job, WorkflowStepDefinition step)
    {
        WorkflowInlineTask inline;

        try
        {
            inline = step?.NodeType == WorkflowNodeType.Task ? Read(step.Config) : null;
        }
        catch (FormatException)
        {
            inline = null;
        }

        if (inline == null || job == null)
            return job;

        var sameJobType = string.Equals(job.WorkerId, inline.WorkerId, StringComparison.Ordinal) && string.Equals(job.JobNameInWorker, inline.JobType, StringComparison.Ordinal);

        return new ScheduledJob
        {
            Id = job.Id,
            ProjectId = job.ProjectId,
            DisplayName = string.IsNullOrWhiteSpace(step.StepName) ? job.DisplayName : step.StepName,
            Description = job.Description,
            Tags = job.Tags,
            JobData = "{}",
            WorkerId = inline.WorkerId,
            JobNameInWorker = inline.JobType,
            RoutingPattern = inline.RoutingPattern ?? (sameJobType ? job.RoutingPattern : null),
            ZombieTimeoutMinutes = job.ZombieTimeoutMinutes,
            ExecutionTimeoutSeconds = job.ExecutionTimeoutSeconds,
            ConcurrentExecutionPolicy = job.ConcurrentExecutionPolicy,
            Version = job.Version,
            IsActive = job.IsActive,
            OwnerWorkflowId = job.OwnerWorkflowId,
            OwnerStepId = job.OwnerStepId,
            CreationDate = job.CreationDate,
            CreatorUserName = job.CreatorUserName,
        };
    }

    /// <summary>
    /// The data of the job behind an inline step: the parts of the step input that hold no expression. Only shown on the
    /// job; runs use the step input.
    /// </summary>
    public static string FixedData(JsonNode input)
        => input is JsonObject ? Importing.ImportWorkflows.SplitExpressions(input).Fixed?.ToJsonString() ?? "{}" : "{}";

    /// <summary>
    /// Merges job data under a step input: what the input sets wins. Used when a job's data moves into a step.
    /// </summary>
    public static JsonNode MergeUnder(string jobData, JsonNode input)
    {
        JsonNode baseData;

        try
        {
            baseData = string.IsNullOrWhiteSpace(jobData) ? null : JsonNode.Parse(jobData);
        }
        catch (JsonException)
        {
            baseData = null;
        }

        return Merge(baseData, input);
    }

    private static JsonNode Merge(JsonNode under, JsonNode over)
    {
        if (over == null)
            return under?.DeepClone();

        if (under is not JsonObject underObject || over is not JsonObject overObject)
            return over.DeepClone();

        var result = (JsonObject)underObject.DeepClone();

        foreach (var (key, value) in overObject)
            result[key] = Merge(result[key], value);

        return result;
    }

    private static string ReadName(JsonObject inline, string name)
    {
        var text = inline[name] is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>()?.Trim() : null;

        if (string.IsNullOrWhiteSpace(text))
            throw new FormatException($"Config.inline.{name}: An inline task needs a {(name == "workerId" ? "worker" : "job type")}.");

        if (text.Length > MaxNameLength)
            throw new FormatException($"Config.inline.{name}: Use at most {MaxNameLength} characters.");

        if (text.Contains("{{", StringComparison.Ordinal))
            throw new FormatException($"Config.inline.{name}: It cannot hold an expression.");

        return text;
    }
}
