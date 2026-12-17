using Fulow.Application.Features.Workflows;
using Fulow.Application.Features.Workflows.CreateWorkflow;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fulow.Application.Workflows;

/// <summary>
/// Steps held inside a node: the body of a ForEach that runs them for every item instead of another workflow, and the
/// body of a TryCatch. The body is kept in the node's configuration under <c>body</c>, as a small definition:
/// <c>{ "steps": [...], "edges": [{ "sourceStepId", "targetStepId", "sourcePort" }] }</c>, with steps in the stored form
/// (<c>id</c>, <c>key</c>, <c>nodeType</c>, <c>jobId</c>, <c>config</c>, <c>input</c>, <c>policy</c>...).
/// </summary>
/// <remarks>
/// The engine runs a body as a run of its own that carries the body as its definition (as a test run carries the draft),
/// started by the node like a SubWorkflow starts a run: once per item for a ForEach, once for a TryCatch. Its steps read
/// <c>input</c> (the item, or the node's input) and each other, not the steps around the node.
/// </remarks>
public static class WorkflowInlineBody
{
    /// <summary>The key of the body in the configuration.</summary>
    public const string BodyKey = "body";

    /// <summary>Most steps a body holds.</summary>
    public const int MaxSteps = 100;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Whether the configuration holds a body.
    /// </summary>
    public static bool HasBody(JsonObject config) => config?[BodyKey] != null;

    /// <summary>
    /// Whether a node of this type can hold a body.
    /// </summary>
    public static bool CanHoldBody(WorkflowNodeType nodeType) => nodeType is WorkflowNodeType.ForEach or WorkflowNodeType.TryCatch;

    /// <summary>
    /// The configuration without its body: what expressions of the node itself may be in.
    /// </summary>
    public static JsonObject WithoutBody(JsonObject config)
    {
        if (!HasBody(config))
            return config;

        var copy = config.DeepClone().AsObject();

        copy.Remove(BodyKey);

        return copy;
    }

    /// <summary>
    /// The body as a definition.
    /// </summary>
    /// <exception cref="FormatException">There is none, or it is malformed.</exception>
    public static WorkflowDefinition Read(JsonObject config)
    {
        if (config?[BodyKey] is not JsonObject body)
            throw new FormatException("Config.body: It must be an object with steps and edges.");

        if (body["steps"] is not JsonArray { Count: > 0 } steps)
            throw new FormatException("Config.body.steps: The body needs at least one step.");

        if (steps.Count > MaxSteps)
            throw new FormatException($"Config.body.steps: A body holds at most {MaxSteps} steps.");

        if (body["edges"] is JsonNode edgesNode && edgesNode is not JsonArray)
            throw new FormatException("Config.body.edges: It must be a list.");

        try
        {
            var definition = new WorkflowDefinition
            {
                SchemaVersion = WorkflowDefinition.CurrentSchemaVersion,
                Steps = steps.Deserialize<List<WorkflowStepDefinition>>(_json) ?? [],
                Edges = (body["edges"] as JsonArray)?.Deserialize<List<WorkflowEdgeDefinition>>(_json) ?? [],
            };

            for (var i = 0; i < definition.Steps.Count; i++)
            {
                var step = definition.Steps[i] ?? throw new FormatException($"Config.body.steps[{i}]: It must be a step.");

                if (step.Id == Guid.Empty)
                    throw new FormatException($"Config.body.steps[{i}].id: Every step of a body needs an id.");

                if (string.IsNullOrWhiteSpace(step.Key))
                    throw new FormatException($"Config.body.steps[{i}].key: Every step of a body needs a key.");

                step.Order = step.Order == 0 ? i + 1 : step.Order;
            }

            if (definition.Steps.GroupBy(s => s.Id).FirstOrDefault(g => g.Count() > 1) is { } repeated)
                throw new FormatException($"Config.body.steps: The id {repeated.Key} is used by more than one step.");

            var ids = definition.Steps.Select(s => s.Id).ToHashSet();

            for (var i = 0; i < definition.Edges.Count; i++)
            {
                if (definition.Edges[i] is not { } edge || !ids.Contains(edge.SourceStepId) || !ids.Contains(edge.TargetStepId))
                    throw new FormatException($"Config.body.edges[{i}]: An edge connects two steps of the body.");
            }

            return definition;
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Config.body: {ex.Message}");
        }
    }

    /// <summary>
    /// Checks the body: the steps and edges with the rules of a definition, each message under the node's path. Like the
    /// steps around it, a step may still miss its job in a draft; publishing and testing check the jobs.
    /// </summary>
    /// <exception cref="FormatException">The body is malformed; the message lists every problem.</exception>
    public static void Validate(JsonObject config)
    {
        var definition = Read(config);

        foreach (var step in definition.Steps)
        {
            if (step.NodeType == WorkflowNodeType.Task && WorkflowInlineTasks.IsInline(step.Config))
                throw new FormatException($"Config.body: Step '{step.StepName ?? step.Key}' is an inline or app step; a body runs steps with a job. Give it a job.");
        }

        var (steps, edges) = ToDtos(definition);
        var errors = WorkflowDefinitionRules.Validate(steps, edges);

        if (!steps.ValidateDAG(edges))
            errors.Add("The steps of the body form a loop.");

        if (errors.Count > 0)
            throw new FormatException($"Config.body: {string.Join(' ', errors)}");
    }

    /// <summary>
    /// The steps of a definition with those of every body inside them, at any depth.
    /// </summary>
    public static IEnumerable<WorkflowStepDefinition> Flatten(IEnumerable<WorkflowStepDefinition> steps)
    {
        foreach (var step in steps ?? [])
        {
            yield return step;

            if (!CanHoldBody(step.NodeType) || !HasBody(step.Config))
                continue;

            WorkflowDefinition body;

            try
            {
                body = Read(step.Config);
            }
            catch (FormatException)
            {
                continue;
            }

            foreach (var inner in Flatten(body.Steps))
                yield return inner;
        }
    }

    private static (List<CreateWorkflowStepDto> Steps, List<CreateWorkflowEdgeDto> Edges) ToDtos(WorkflowDefinition definition)
    {
        var steps = definition.Steps.ConvertAll(s => new CreateWorkflowStepDto
        {
            TempId = s.Id.ToString(),
            Key = s.Key,
            NodeType = s.NodeType,
            JobId = s.JobId,
            StepName = string.IsNullOrWhiteSpace(s.StepName) ? s.Key : s.StepName,
            Config = s.Config,
            Input = s.Input,
            Policy = s.Policy,
            RateLimits = s.RateLimits,
            Disabled = s.Disabled,
        });

        var edges = definition.Edges.ConvertAll(e => new CreateWorkflowEdgeDto
        {
            SourceTempId = e.SourceStepId.ToString(),
            TargetTempId = e.TargetStepId.ToString(),
            SourcePort = e.SourcePort,
            EdgeConfigJson = e.EdgeConfigJson,
        });

        return (steps, edges);
    }
}
