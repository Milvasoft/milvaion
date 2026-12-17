using Fulow.Application.Dtos.WorkflowDtos;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fulow.Application.Features.Workflows;

/// <summary>
/// Compares two versions of a workflow.
/// </summary>
public static class WorkflowDiff
{
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// What changed from one version to another. Positions on the canvas are left out.
    /// </summary>
    public static WorkflowDiffDto Compare(WorkflowSnapshot from, WorkflowSnapshot to)
    {
        var diff = new WorkflowDiffDto();

        AddChanges(diff.Settings, Settings(from), Settings(to));

        var fromSteps = from.Steps.DistinctBy(s => s.Id).ToDictionary(s => s.Id);
        var toSteps = to.Steps.DistinctBy(s => s.Id).ToDictionary(s => s.Id);

        foreach (var id in fromSteps.Keys.Union(toSteps.Keys))
        {
            fromSteps.TryGetValue(id, out var old);
            toSteps.TryGetValue(id, out var current);

            var fields = new List<WorkflowFieldDiffDto>();

            if (old != null && current != null)
                AddChanges(fields, Fields(old), Fields(current));

            if (old != null && current != null && fields.Count == 0)
                continue;

            diff.Steps.Add(new WorkflowStepDiffDto
            {
                StepId = id,
                Key = (current ?? old).Key,
                StepName = (current ?? old).StepName,
                Change = old == null ? "added" : current == null ? "removed" : "changed",
                Fields = fields,
            });
        }

        var fromEdges = from.Edges ?? [];
        var toEdges = to.Edges ?? [];

        diff.Edges.AddRange(fromEdges.ExceptBy(toEdges.Select(Identity), Identity).Select(e => Edge(e, "removed", fromSteps)));
        diff.Edges.AddRange(toEdges.ExceptBy(fromEdges.Select(Identity), Identity).Select(e => Edge(e, "added", toSteps)));

        return diff;
    }

    private static JsonObject Settings(WorkflowSnapshot version) => JsonSerializer.SerializeToNode(new
    {
        version.Name,
        version.FailureStrategy,
        version.MaxStepRetries,
        version.MaxRetryAfter,
        version.TimeoutSeconds,
        version.CronExpression,
        TimeZoneId = version.TimeZoneId ?? ScheduledJob.DefaultTimeZoneId,
        version.OverlapPolicy,
        version.MaxConcurrentRuns,
        version.DeadlineSeconds,
        version.InputSchema,
    }, _jsonOptions).AsObject();

    private static JsonObject Fields(WorkflowStepSnapshot step) => JsonSerializer.SerializeToNode(new
    {
        step.Key,
        step.StepName,
        step.NodeType,
        step.JobId,
        step.Config,
        step.Input,
        step.Policy,
        step.RateLimits,
        step.DelaySeconds,
        step.Disabled,
    }, _jsonOptions).AsObject();

    private static void AddChanges(List<WorkflowFieldDiffDto> changes, JsonObject from, JsonObject to)
    {
        foreach (var (field, value) in to)
        {
            if (!JsonNode.DeepEquals(from[field], value))
                changes.Add(new WorkflowFieldDiffDto { Field = field, From = from[field]?.DeepClone(), To = value?.DeepClone() });
        }
    }

    private static (Guid, Guid, string) Identity(WorkflowEdgeSnapshot edge) => (edge.SourceStepId, edge.TargetStepId, edge.SourcePort);

    private static WorkflowEdgeDiffDto Edge(WorkflowEdgeSnapshot edge, string change, Dictionary<Guid, WorkflowStepSnapshot> steps) => new()
    {
        Change = change,
        SourceKey = steps.GetValueOrDefault(edge.SourceStepId)?.Key,
        SourcePort = edge.SourcePort,
        TargetKey = steps.GetValueOrDefault(edge.TargetStepId)?.Key,
    };
}
