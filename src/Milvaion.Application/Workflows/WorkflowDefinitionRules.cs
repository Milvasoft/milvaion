using Milvaion.Application.Features.Workflows.CreateWorkflow;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// Checks of a workflow definition that are made when it is saved.
/// </summary>
public static class WorkflowDefinitionRules
{
    /// <summary>
    /// Validates condition expressions and data mappings.
    /// </summary>
    /// <returns>One message per problem, naming the step and the field.</returns>
    public static List<string> Validate(List<CreateWorkflowStepDto> steps, List<CreateWorkflowEdgeDto> edges)
    {
        var errors = new List<string>();

        // Missing or repeated temp ids have their own rules.
        var stepsById = (steps ?? []).Where(s => !string.IsNullOrWhiteSpace(s?.TempId)).GroupBy(s => s.TempId).ToDictionary(g => g.Key, g => g.First());
        var edgeList = (edges ?? []).Where(e => e?.SourceTempId != null && e.TargetTempId != null).ToList();

        foreach (var step in stepsById.Values)
        {
            var name = string.IsNullOrWhiteSpace(step.StepName) ? step.TempId : step.StepName;
            var upstream = new HashSet<string>();

            CollectUpstream(step.TempId, edgeList, upstream);

            if (step.NodeType == WorkflowNodeType.Condition)
                Check($"Step '{name}', condition", () => ValidateCondition(step, upstream));

            if (step.NodeType == WorkflowNodeType.Task && !string.IsNullOrWhiteSpace(step.DataMappings))
                Check($"Step '{name}', data mappings", () => ValidateMappings(step, upstream));
        }

        return errors;

        void Check(string field, Action check)
        {
            try
            {
                check();
            }
            catch (FormatException ex)
            {
                errors.Add($"{field}: {ex.Message}");
            }
        }

        void ValidateCondition(CreateWorkflowStepDto step, HashSet<string> upstream)
        {
            foreach (var clause in ConditionExpression.ParseClauses(ReadExpression(step.NodeConfigJson)))
                CheckSource(clause.StepRef, upstream);
        }

        void ValidateMappings(CreateWorkflowStepDto step, HashSet<string> upstream)
        {
            foreach (var mapping in StepDataMapping.Parse(step.DataMappings))
                CheckSource(mapping.StepRef, upstream);
        }

        void CheckSource(string stepRef, HashSet<string> upstream)
        {
            if (stepRef == null)
            {
                if (!upstream.Any(IsTask))
                    throw new FormatException("There is no task step before this step to read from.");
            }
            else if (!upstream.Any(id => IsTask(id) && IsSameStep(id, stepRef)))
                throw new FormatException($"'{stepRef}' is not a task step before this step.");
        }

        bool IsTask(string id) => stepsById.TryGetValue(id, out var step) && step.NodeType == WorkflowNodeType.Task;
    }

    /// <summary>
    /// The expression in a Condition node's config, or null when there is none.
    /// </summary>
    /// <exception cref="FormatException">The config is malformed.</exception>
    public static string ReadExpression(string nodeConfigJson)
    {
        if (string.IsNullOrWhiteSpace(nodeConfigJson))
            return null;

        try
        {
            if (JsonNode.Parse(nodeConfigJson) is JsonObject config)
            {
                var expression = config["expression"];

                if (expression == null)
                    return null;

                if (expression is JsonValue value && value.TryGetValue<string>(out var text))
                    return text;
            }
        }
        catch (JsonException)
        {
            // Reported below.
        }

        throw new FormatException("The node config must be a JSON object with a text expression.");
    }

    // Ids of saved steps are GUIDs, which the engine compares as GUIDs; temporary ids are matched exactly.
    private static bool IsSameStep(string id, string stepRef)
        => id == stepRef || (Guid.TryParse(id, out var left) && Guid.TryParse(stepRef, out var right) && left == right);

    private static void CollectUpstream(string stepId, List<CreateWorkflowEdgeDto> edges, HashSet<string> found)
    {
        foreach (var edge in edges.Where(e => e.TargetTempId == stepId))
        {
            if (found.Add(edge.SourceTempId))
                CollectUpstream(edge.SourceTempId, edges, found);
        }
    }
}
