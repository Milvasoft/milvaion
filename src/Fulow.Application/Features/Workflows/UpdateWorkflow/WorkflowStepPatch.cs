using Fulow.Application.Dtos.WorkflowDtos;
using Fulow.Application.Features.Workflows.CreateWorkflow;
using Milvasoft.Fulow.Sdk.Domain.JsonModels;
using System.Text.Json.Nodes;

namespace Fulow.Application.Features.Workflows.UpdateWorkflow;

/// <summary>
/// Changes one step of a workflow without its caller sending the others. The definition is rebuilt from what is
/// stored, so the other steps go back exactly as they are, secret references included, and nobody has to repeat them.
/// </summary>
public static class WorkflowStepPatch
{
    /// <summary>
    /// The stored steps as an update sends them: each keeps its id (as its temp id) and its key.
    /// </summary>
    public static List<CreateWorkflowStepDto> ToSteps(IEnumerable<WorkflowStepDto> steps) => [.. (steps ?? []).Select(s => new CreateWorkflowStepDto
    {
        TempId = s.Id.ToString(),
        Key = s.Key,
        NodeType = s.NodeType,
        JobId = s.JobId,
        StepName = s.StepName,
        Order = s.Order,
        Config = s.Config?.DeepClone().AsObject(),
        Input = s.Input?.DeepClone(),
        Policy = s.Policy,
        RateLimits = s.RateLimits,
        DelaySeconds = s.DelaySeconds,
        Disabled = s.Disabled,
        PositionX = s.PositionX,
        PositionY = s.PositionY,
    })];

    /// <summary>
    /// The stored edges as an update sends them.
    /// </summary>
    public static List<CreateWorkflowEdgeDto> ToEdges(IEnumerable<WorkflowEdgeDto> edges) => [.. (edges ?? []).Select(e => new CreateWorkflowEdgeDto
    {
        SourceTempId = e.SourceStepId.ToString(),
        TargetTempId = e.TargetStepId.ToString(),
        SourcePort = e.SourcePort,
        TargetPort = e.TargetPort,
        Label = e.Label,
        Order = e.Order,
        EdgeConfigJson = e.EdgeConfigJson,
    })];

    /// <summary>
    /// Applies the change to the step with the key. Input and config are merged as a JSON merge patch (RFC 7386): a
    /// property set to null is removed, an object is merged into the one there, anything else replaces it.
    /// </summary>
    /// <returns>Why the change cannot be made, or null when it was made.</returns>
    public static string Apply(List<CreateWorkflowStepDto> steps, string stepKey, WorkflowStepChange change)
    {
        var step = steps.FirstOrDefault(s => string.Equals(s.Key, stepKey, StringComparison.Ordinal));

        if (step == null)
            return $"The workflow has no step with the key '{stepKey}'. The keys are: {string.Join(", ", steps.Select(s => s.Key))}.";

        if (change == null || !change.HasChanges)
            return "Nothing to change. Send at least one of stepName, input, config, policy, rateLimits, delaySeconds or disabled.";

        if (change.StepName is { } name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return "The step name cannot be empty.";

            step.StepName = name;
        }

        if (change.Input is { } input)
            step.Input = Merge(step.Input, input);

        if (change.Config is { } config)
        {
            var merged = Merge(step.Config, config);

            if (merged is not (null or JsonObject))
                return "The config of a step must be an object.";

            step.Config = merged as JsonObject;
        }

        if (change.Policy is { } policy)
            step.Policy = policy;

        // An empty list takes every rate limit off the step.
        if (change.RateLimits is { } rateLimits)
            step.RateLimits = rateLimits.Count == 0 ? null : rateLimits;

        if (change.DelaySeconds is { } delay)
            step.DelaySeconds = delay;

        if (change.Disabled is { } disabled)
            step.Disabled = disabled;

        return null;
    }

    /// <summary>
    /// JSON merge patch (RFC 7386) of <paramref name="patch"/> into a copy of <paramref name="target"/>.
    /// </summary>
    public static JsonNode Merge(JsonNode target, JsonNode patch)
    {
        if (patch is not JsonObject patchObject)
            return patch?.DeepClone();

        var result = target is JsonObject targetObject ? targetObject.DeepClone().AsObject() : [];

        foreach (var (name, value) in patchObject)
        {
            if (value == null)
                result.Remove(name);
            else
                result[name] = Merge(result[name], value);
        }

        return result;
    }
}

/// <summary>
/// What to change in a step; null leaves a field as it is.
/// </summary>
public class WorkflowStepChange
{
    /// <summary>New display name.</summary>
    public string StepName { get; set; }

    /// <summary>Merged into the input of the step.</summary>
    public JsonNode Input { get; set; }

    /// <summary>Merged into the config of the step.</summary>
    public JsonObject Config { get; set; }

    /// <summary>Replaces the retry policy of the step.</summary>
    public WorkflowStepPolicy Policy { get; set; }

    /// <summary>Replaces the rate limits of the step; an empty list removes them.</summary>
    public List<RateLimitUse> RateLimits { get; set; }

    /// <summary>New delay before the step runs.</summary>
    public int? DelaySeconds { get; set; }

    /// <summary>Turns the step off or on.</summary>
    public bool? Disabled { get; set; }

    /// <summary>Whether anything is to change.</summary>
    public bool HasChanges => StepName != null || Input != null || Config != null || Policy != null || RateLimits != null || DelaySeconds != null || Disabled != null;
}
