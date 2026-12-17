using Fulow.Application.Features.Workflows.CreateWorkflow;
using Fulow.Application.Workflows;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fulow.Application.Features.Workflows;

/// <summary>
/// Builds the stored definition out of the steps and edges of a request.
/// </summary>
public static class WorkflowDefinitionBuilder
{
    /// <summary>
    /// Builds a definition. Steps without a key get one made from their name.
    /// </summary>
    public static WorkflowDefinition Build(List<CreateWorkflowStepDto> steps,
                                           List<CreateWorkflowEdgeDto> edges,
                                           Dictionary<string, Guid> tempIdToRealId,
                                           JsonObject inputSchema,
                                           JsonArray notes)
    {
        var definition = new WorkflowDefinition
        {
            SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
            InputSchema = InputSchemaOrder.Keep(inputSchema),
            Notes = notes,
        };

        var keys = steps.Where(s => !string.IsNullOrWhiteSpace(s.Key)).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);

        foreach (var step in steps)
        {
            var isTask = step.NodeType == WorkflowNodeType.Task;

            definition.Steps.Add(new WorkflowStepDefinition
            {
                Id = tempIdToRealId[step.TempId],
                Key = string.IsNullOrWhiteSpace(step.Key) ? WorkflowStepKey.Create(step.StepName, keys) : step.Key,
                NodeType = step.NodeType,
                JobId = isTask && step.JobId.HasValue && step.JobId.Value != Guid.Empty ? step.JobId : null,
                StepName = step.StepName,
                Order = step.Order,
                Config = step.NodeType == WorkflowNodeType.Agent ? WorkflowAgents.WithToolKindNames(step.Config) : step.Config,
                Input = isTask || step.NodeType is WorkflowNodeType.SubWorkflow or WorkflowNodeType.ForEach or WorkflowNodeType.Agent or WorkflowNodeType.TryCatch ? step.Input : null,
                Policy = isTask ? step.Policy : null,
                RateLimits = isTask && step.RateLimits is { Count: > 0 } rateLimits ? [.. rateLimits] : null,
                DelaySeconds = step.DelaySeconds,
                Disabled = step.Disabled,
                PositionX = step.PositionX,
                PositionY = step.PositionY,
            });
        }

        foreach (var edge in edges ?? [])
        {
            if (!tempIdToRealId.TryGetValue(edge.SourceTempId, out var sourceId) || !tempIdToRealId.TryGetValue(edge.TargetTempId, out var targetId))
                continue;

            definition.Edges.Add(new WorkflowEdgeDefinition
            {
                SourceStepId = sourceId,
                TargetStepId = targetId,
                SourcePort = string.IsNullOrWhiteSpace(edge.SourcePort) ? null : edge.SourcePort.Trim(),
                TargetPort = edge.TargetPort,
                Label = edge.Label,
                Order = edge.Order,
                EdgeConfigJson = edge.EdgeConfigJson,
            });
        }

        return definition;
    }

    /// <summary>
    /// Whether two definitions are the same, whatever the order of their steps, edges and JSON properties, and whatever
    /// their layout: where steps and notes are drawn makes no new version.
    /// </summary>
    public static bool AreEqual(WorkflowDefinition left, WorkflowDefinition right) => JsonNode.DeepEquals(Normalize(left), Normalize(right));

    // Where things are drawn on the canvas: the layout, not what the workflow does. The diff leaves it out too.
    private static readonly string[] _stepLayout = [nameof(WorkflowStepDefinition.PositionX), nameof(WorkflowStepDefinition.PositionY)];
    private static readonly string[] _noteLayout = ["x", "y", "width", "height"];

    private static JsonNode Normalize(WorkflowDefinition definition)
    {
        var node = JsonSerializer.SerializeToNode(new WorkflowDefinition
        {
            InputSchema = definition?.InputSchema,
            Notes = definition?.Notes is { Count: > 0 } notes ? notes : null,
            Steps = [.. (definition?.Steps ?? []).OrderBy(s => s.Id)],
            Edges = [.. (definition?.Edges ?? []).OrderBy(e => e.SourceStepId).ThenBy(e => e.TargetStepId).ThenBy(e => e.SourcePort, StringComparer.Ordinal).ThenBy(e => e.Order)],
        });

        foreach (var step in ItemsOf(node, nameof(WorkflowDefinition.Steps)))
            RemoveProperties(step, _stepLayout);

        foreach (var note in ItemsOf(node, nameof(WorkflowDefinition.Notes)))
            RemoveProperties(note, _noteLayout);

        return node;
    }

    private static IEnumerable<JsonObject> ItemsOf(JsonNode node, string name)
        => node is JsonObject owner && owner.FirstOrDefault(p => string.Equals(p.Key, name, StringComparison.OrdinalIgnoreCase)).Value is JsonArray items
            ? items.OfType<JsonObject>()
            : [];

    private static void RemoveProperties(JsonObject item, string[] names)
    {
        foreach (var key in item.Select(p => p.Key).Where(k => names.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList())
            item.Remove(key);
    }
}
