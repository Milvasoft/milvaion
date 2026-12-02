using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Workflows.Expressions;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// Checks of a workflow definition that are made when it is saved.
/// </summary>
public static class WorkflowDefinitionRules
{
    /// <summary>
    /// Validates keys, configuration and input of the steps.
    /// </summary>
    /// <returns>One message per problem, naming the step and the field.</returns>
    public static List<string> Validate(List<CreateWorkflowStepDto> steps, List<CreateWorkflowEdgeDto> edges)
    {
        var errors = new List<string>();

        // Missing or repeated temp ids have their own rules.
        var stepsById = (steps ?? []).Where(s => !string.IsNullOrWhiteSpace(s?.TempId)).GroupBy(s => s.TempId).ToDictionary(g => g.Key, g => g.First());
        var edgeList = (edges ?? []).Where(e => e?.SourceTempId != null && e.TargetTempId != null).ToList();

        foreach (var group in stepsById.Values.Where(s => !string.IsNullOrWhiteSpace(s.Key)).GroupBy(s => s.Key, StringComparer.Ordinal).Where(g => g.Count() > 1))
            errors.Add($"Step '{NameOf(group.Last())}', Key: '{group.Key}' is used by another step.");

        foreach (var step in stepsById.Values)
        {
            var upstream = new HashSet<string>();

            CollectUpstream(step.TempId, edgeList, upstream);

            var upstreamKeys = upstream.Select(id => stepsById.GetValueOrDefault(id)?.Key).Where(k => !string.IsNullOrWhiteSpace(k)).ToHashSet(StringComparer.Ordinal);

            Check(step, () =>
            {
                if (!string.IsNullOrWhiteSpace(step.Key) && !WorkflowStepKey.IsValid(step.Key))
                    throw new FormatException("Key: Use 1 to 50 lowercase letters, digits and underscores, starting with a letter.");
            });

            Check(step, () => ValidateConfig(step, upstreamKeys));

            if (step.NodeType == WorkflowNodeType.Task)
                Check(step, () => ValidateInput(step.Input, upstreamKeys));
        }

        return errors;

        void Check(CreateWorkflowStepDto step, Action check)
        {
            try
            {
                check();
            }
            catch (FormatException ex)
            {
                errors.Add($"Step '{NameOf(step)}', {ex.Message}");
            }
        }
    }

    /// <summary>
    /// The condition of a node: a text that is exactly one expression.
    /// </summary>
    /// <exception cref="FormatException">There is none, or it is malformed.</exception>
    public static ExpressionTemplate ReadCondition(JsonNode expression, string path)
    {
        if (expression is not JsonValue value || value.GetValueKind() != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetValue<string>()))
            throw new FormatException($"{path}: A condition needs an expression.");

        var template = WorkflowTemplates.Parse(value.GetValue<string>().Trim(), path);

        return template.IsSingleExpression ? template : throw new FormatException($"{path}: It must be exactly one {{{{ ... }}}} expression.");
    }

    private static void ValidateConfig(CreateWorkflowStepDto step, HashSet<string> upstreamKeys)
    {
        switch (step.NodeType)
        {
            case WorkflowNodeType.Condition:
                ReadCondition(step.Config?["expression"], "Config.expression");
                break;

            case WorkflowNodeType.Task:
            case WorkflowNodeType.Merge:
                break;

            default:
                throw new FormatException($"NodeType: {step.NodeType} is not supported.");
        }

        CheckReferences(step.Config, "Config", upstreamKeys);
    }

    private static void ValidateInput(JsonNode input, HashSet<string> upstreamKeys)
    {
        if (input == null)
            return;

        if (input is not JsonObject)
            throw new FormatException("Input: It must be a JSON object.");

        CheckReferences(input, "Input", upstreamKeys);
    }

    private static void CheckReferences(JsonNode node, string path, HashSet<string> upstreamKeys)
    {
        foreach (var (where, template) in WorkflowTemplates.Find(node, path))
        {
            var unknown = template.StepKeys.FirstOrDefault(k => !upstreamKeys.Contains(k));

            if (unknown != null)
                throw new FormatException($"{where}: '{unknown}' is not a step before this step.");
        }
    }

    private static string NameOf(CreateWorkflowStepDto step) => string.IsNullOrWhiteSpace(step.StepName) ? step.TempId : step.StepName;

    private static void CollectUpstream(string stepId, List<CreateWorkflowEdgeDto> edges, HashSet<string> found)
    {
        foreach (var edge in edges.Where(e => e.TargetTempId == stepId))
        {
            if (found.Add(edge.SourceTempId))
                CollectUpstream(edge.SourceTempId, edges, found);
        }
    }
}
