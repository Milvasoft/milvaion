using Fulow.Application.Interfaces.Secrets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fulow.Application.Workflows;

/// <summary>
/// Upgrades version 1 workflow definitions (condition clauses, data mappings, job data overrides) to version 2.
/// </summary>
/// <remarks>
/// Runs on every read of a version 1 definition, so it gives the same result each time and never throws. What cannot be
/// converted is kept in a form that fails the step when it runs, as it did in version 1.
/// </remarks>
public static class WorkflowUpgrader
{
    private static readonly JsonDocumentOptions _documentOptions = new() { AllowDuplicateProperties = false };

    /// <summary>
    /// Upgrades a definition in place. Does nothing when it is current.
    /// </summary>
    public static void Upgrade(WorkflowDefinition definition)
    {
        if (definition == null || definition.SchemaVersion >= WorkflowDefinition.CurrentSchemaVersion)
            return;

        definition.Steps ??= [];
        definition.Edges ??= [];

        var taken = definition.Steps.Where(s => s.Key != null).Select(s => s.Key).ToHashSet(StringComparer.Ordinal);

        foreach (var step in definition.Steps)
            step.Key ??= WorkflowStepKey.Create(step.StepName, taken);

        var steps = definition.Steps.DistinctBy(s => s.Id).ToDictionary(s => s.Id);

        foreach (var step in definition.Steps)
        {
            var parents = GetParentKeys(step.Id, steps, definition.Edges);

            if (step.NodeType == WorkflowNodeType.Condition)
                step.Config ??= UpgradeCondition(step.NodeConfigJson, parents, steps);
            else if (step.NodeType == WorkflowNodeType.Task)
                step.Input ??= UpgradeInput(step.JobDataOverride, step.DataMappings, parents, steps);

            step.NodeConfigJson = null;

            // The mappings and the override of a task stay: it runs with them until its input is edited.
            if (step.Input == null)
            {
                step.DataMappings = null;
                step.JobDataOverride = null;
            }
        }

        foreach (var edge in definition.Edges)
        {
            // Only conditions had ports.
            var fromCondition = steps.TryGetValue(edge.SourceStepId, out var source) && source.NodeType == WorkflowNodeType.Condition;

            edge.SourcePort = fromCondition && !string.IsNullOrWhiteSpace(edge.SourcePort) ? edge.SourcePort.Trim().ToLowerInvariant() : null;
        }

        definition.SchemaVersion = WorkflowDefinition.CurrentSchemaVersion;
    }

    /// <summary>
    /// Upgrades a stored version of a workflow in place. Does nothing when it is current.
    /// </summary>
    public static void Upgrade(WorkflowSnapshot snapshot)
    {
        if (snapshot == null || snapshot.SchemaVersion >= WorkflowDefinition.CurrentSchemaVersion)
            return;

        var definition = ToDefinition(snapshot);

        Upgrade(definition);

        var old = (snapshot.Steps ?? []).DistinctBy(s => s.Id).ToDictionary(s => s.Id);

        snapshot.Steps = definition.Steps.ConvertAll(s =>
        {
            var step = ToSnapshot(s, snapshot.Id);

            if (old.TryGetValue(s.Id, out var oldStep))
            {
                step.JobName = oldStep.JobName;
                step.JobVersion = oldStep.JobVersion;
            }

            return step;
        });
        snapshot.Edges = definition.Edges.ConvertAll(e => ToSnapshot(e, snapshot.Id));
        snapshot.SchemaVersion = WorkflowDefinition.CurrentSchemaVersion;
    }

    /// <summary>
    /// Whether the step still runs with its version 1 data mappings and job data override.
    /// </summary>
    public static bool HasVersion1Input(WorkflowStepDefinition step) => step.DataMappings != null || step.JobDataOverride != null;

    /// <summary>
    /// Keeps the version 1 input of the steps of an edited definition, for those whose input and parents were not edited.
    /// </summary>
    public static void KeepVersion1Input(WorkflowDefinition definition, IEnumerable<WorkflowStepDefinition> oldSteps)
    {
        var steps = definition.Steps.ToDictionary(s => s.Id);

        foreach (var old in oldSteps.Where(HasVersion1Input))
        {
            if (!steps.TryGetValue(old.Id, out var step) || step.NodeType != WorkflowNodeType.Task)
                continue;

            var input = UpgradeInput(old.JobDataOverride, old.DataMappings, GetParentKeys(step.Id, steps, definition.Edges), steps);

            if (!JsonNode.DeepEquals(input, step.Input))
                continue;

            step.DataMappings = old.DataMappings;
            step.JobDataOverride = old.JobDataOverride;
        }
    }

    /// <summary>
    /// The definition a stored version of a workflow holds.
    /// </summary>
    public static WorkflowDefinition ToDefinition(WorkflowSnapshot snapshot) => new()
    {
        SchemaVersion = snapshot.SchemaVersion,
        InputSchema = snapshot.InputSchema,
        Notes = snapshot.Notes,
        Steps = (snapshot.Steps ?? []).ConvertAll(s => new WorkflowStepDefinition
        {
            Id = s.Id,
            Key = s.Key,
            NodeType = s.NodeType,
            JobId = s.JobId,
            StepName = s.StepName,
            Order = s.Order,
            Config = s.Config,
            Input = s.Input,
            Policy = s.Policy,
            RateLimits = s.RateLimits,
            NodeConfigJson = s.NodeConfigJson,
            DataMappings = s.DataMappings,
            JobDataOverride = s.JobDataOverride,
            DelaySeconds = s.DelaySeconds,
            Disabled = s.Disabled,
            PositionX = s.PositionX,
            PositionY = s.PositionY,
        }),
        Edges = (snapshot.Edges ?? []).ConvertAll(e => new WorkflowEdgeDefinition
        {
            SourceStepId = e.SourceStepId,
            TargetStepId = e.TargetStepId,
            SourcePort = e.SourcePort,
            TargetPort = e.TargetPort,
            Label = e.Label,
            Order = e.Order,
            EdgeConfigJson = e.EdgeConfigJson,
        }),
    };

    /// <summary>
    /// A step as it is stored in a workflow version.
    /// </summary>
    public static WorkflowStepSnapshot ToSnapshot(WorkflowStepDefinition step, Guid workflowId) => new()
    {
        Id = step.Id,
        WorkflowId = workflowId,
        Key = step.Key,
        NodeType = step.NodeType,
        JobId = step.JobId,
        StepName = step.StepName,
        Order = step.Order,
        Config = step.Config,
        Input = step.Input,
        DataMappings = step.DataMappings,
        JobDataOverride = step.JobDataOverride,
        Policy = step.Policy,
        RateLimits = step.RateLimits,
        DelaySeconds = step.DelaySeconds,
        Disabled = step.Disabled,
        PositionX = step.PositionX,
        PositionY = step.PositionY,
    };

    /// <summary>
    /// An edge as it is stored in a workflow version.
    /// </summary>
    public static WorkflowEdgeSnapshot ToSnapshot(WorkflowEdgeDefinition edge, Guid workflowId) => new()
    {
        Id = Guid.CreateVersion7(),
        WorkflowId = workflowId,
        SourceStepId = edge.SourceStepId,
        TargetStepId = edge.TargetStepId,
        SourcePort = edge.SourcePort,
        TargetPort = edge.TargetPort,
        Label = edge.Label,
        Order = edge.Order,
        EdgeConfigJson = edge.EdgeConfigJson,
    };

    #region Conditions

    private static JsonObject UpgradeCondition(string nodeConfigJson, List<string> parents, Dictionary<Guid, WorkflowStepDefinition> steps)
    {
        string expression = null;

        try
        {
            expression = (Parse(nodeConfigJson) as JsonObject)?["expression"]?.ToString();

            // Checks every clause before any is rewritten.
            ConditionExpression.ParseClauses(expression);

            var converted = ConditionExpression.RewriteClauses(expression, c => $"({ConvertClause(ConditionClause.Parse(c), parents, steps)})");

            return new JsonObject { ["expression"] = $"{{{{ {converted} }}}}" };
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            return expression == null ? null : new JsonObject { ["expression"] = expression };
        }
    }

    private static string ConvertClause(ConditionClause clause, List<string> parents, Dictionary<Guid, WorkflowStepDefinition> steps)
    {
        var keys = clause.StepRef == null ? parents : [FindKey(clause.StepRef, steps)];

        if (keys.Count == 0)
            throw new FormatException("The condition has no task step before it.");

        if (clause.ChecksStatus)
        {
            var status = Enum.Parse<WorkflowStepStatus>(clause.Value, ignoreCase: true);

            return string.Join(" && ", keys.Select(k => $"steps.{k}.status {clause.Operator} '{status}'"));
        }

        if (keys.Count == 1)
            return Compare(keys[0]);

        // Parents without a result were left out, unless none had one; then the field counted as missing.
        var allMatch = string.Join(" && ", keys.Select(k => $"(steps.{k}.result == null || {Compare(k)})"));

        return clause.Operator == "!=" ? allMatch : $"{allMatch} && ({string.Join(" || ", keys.Select(k => $"steps.{k}.result != null"))})";

        string Compare(string key)
        {
            var value = $"steps.{key}.result{ToPath(clause.FieldPath)}";
            var missing = clause.Operator == "!=" ? "true" : "false";

            return clause.Operator is "==" or "!="
                ? $"({value} == null ? {missing} : lower(toString({value})) {clause.Operator} lower({Quote(clause.Value)}))"
                : $"({value} == null ? {missing} : toNumber({value}) {clause.Operator} toNumber({Quote(clause.Value)}))";
        }
    }

    #endregion

    #region Input

    private static JsonNode UpgradeInput(string jobDataOverride, string dataMappings, List<string> parents, Dictionary<Guid, WorkflowStepDefinition> steps)
    {
        var hasOverride = !string.IsNullOrWhiteSpace(jobDataOverride);
        var hasMappings = !string.IsNullOrWhiteSpace(dataMappings);

        if (!hasOverride && !hasMappings)
            return null;

        try
        {
            var input = new JsonObject();

            if (hasOverride)
                input = EscapeTemplates(Parse(jobDataOverride)) as JsonObject ?? throw new FormatException("The job data override is not a JSON object.");

            if (hasMappings)
            {
                // Of several mappings to one target, the last one that had a value won.
                var expressions = new Dictionary<string, string>(StringComparer.Ordinal);

                foreach (var mapping in StepDataMapping.Parse(dataMappings))
                {
                    var expression = ConvertMapping(mapping, parents, steps);

                    expressions[mapping.TargetPath] = expressions.TryGetValue(mapping.TargetPath, out var earlier) ? $"{expression} ?? {earlier}" : expression;
                }

                foreach (var (target, expression) in expressions)
                    WorkflowJsonPath.SetValue(input, target, $"{{{{ {expression} }}}}");
            }

            return input.Count == 0 ? null : input;
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            // Not an object, so the step fails when it runs.
            return JsonValue.Create(hasOverride ? jobDataOverride : dataMappings);
        }
    }

    private static string ConvertMapping(StepDataMapping mapping, List<string> parents, Dictionary<Guid, WorkflowStepDefinition> steps)
    {
        var keys = mapping.StepRef == null ? parents : [FindKey(mapping.StepRef, steps)];

        if (keys.Count == 0)
            throw new FormatException("The data mapping has no parent step to read from.");

        var path = mapping.SourcePath == StepDataMapping.WholeResult ? string.Empty : ToPath(mapping.SourcePath);

        return string.Join(" ?? ", keys.Select(k => $"steps.{k}.result{path}"));
    }

    // Version 1 data was literal: "{{" in it was no expression, unless it is a secret reference.
    private static JsonNode EscapeTemplates(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                var escapedObject = new JsonObject();

                foreach (var (key, value) in obj)
                    escapedObject[key] = EscapeTemplates(value);

                return escapedObject;

            case JsonArray array:
                var escapedArray = new JsonArray();

                foreach (var item in array)
                    escapedArray.Add(EscapeTemplates(item));

                return escapedArray;

            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                return JsonValue.Create(EscapeTemplate(value.GetValue<string>()));

            default:
                return node?.DeepClone();
        }
    }

    private static string EscapeTemplate(string text)
    {
        var result = new StringBuilder();
        var position = 0;

        while (text.IndexOf("{{", position, StringComparison.Ordinal) is var open && open >= 0)
        {
            result.Append(text, position, open - position);

            var secret = SecretReferences.Pattern.Match(text, open);

            if (secret.Success && secret.Index == open)
            {
                result.Append(secret.Value);
                position = open + secret.Length;
            }
            else
            {
                result.Append("{{ '{{' }}");
                position = open + 2;
            }
        }

        return result.Append(text, position, text.Length - position).ToString();
    }

    #endregion

    private static List<string> GetParentKeys(Guid stepId, Dictionary<Guid, WorkflowStepDefinition> steps, List<WorkflowEdgeDefinition> edges)
        => WorkflowGraph.GetUpstreamTasks(stepId, steps, edges).ConvertAll(id => steps[id].Key);

    private static string FindKey(string stepRef, Dictionary<Guid, WorkflowStepDefinition> steps)
        => Guid.TryParse(stepRef, out var id) && steps.TryGetValue(id, out var step) && step.NodeType == WorkflowNodeType.Task
            ? step.Key
            : throw new FormatException($"'{stepRef}' is not a task step of the workflow.");

    private static string ToPath(string path) => string.Concat(path.TrimStart('$', '.').Split('.').Select(s => $"[{Quote(s)}]"));

    private static string Quote(string text) => $"'{text.Replace("\\", "\\\\").Replace("'", "\\'")}'";

    private static JsonNode Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonNode.Parse(json, documentOptions: _documentOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
