using Milvaion.Application.Features.Workflows;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Workflows;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Importing;

/// <summary>
/// Shared steps of building imported workflows: placeholders, splitting job data from expressions, and checking a
/// workflow the way the API checks a saved one.
/// </summary>
public static class ImportWorkflows
{
    /// <summary>
    /// A step that stands in for a node that could not be converted: a Delay of zero seconds, so the edges stay and the
    /// builder shows where the node was. The workflow is created disabled.
    /// </summary>
    public static ImportStepSpec Placeholder(string key, string name, string sourceType, string reason, double? x = null, double? y = null) => new()
    {
        Key = key,
        Name = ImportNames.DisplayName($"TODO: {name}"),
        NodeType = WorkflowNodeType.Delay,
        Config = new JsonObject { ["seconds"] = 0 },
        SourceType = sourceType,
        X = x,
        Y = y,
        Status = ImportItemStatus.NeedsAttention,
        Notes = [new ImportNote(ImportNoteLevel.Attention, reason)],
    };

    /// <summary>
    /// Splits job data into what is fixed, for the job, and the values that hold expressions, for the step input. A
    /// list that holds an expression moves as a whole, since the input replaces lists.
    /// </summary>
    public static (JsonNode Fixed, JsonObject Input) SplitExpressions(JsonNode data)
    {
        if (data is not JsonObject obj)
            return (data, null);

        var input = new JsonObject();
        var fixedPart = new JsonObject();

        foreach (var (key, value) in obj)
        {
            switch (value)
            {
                case JsonObject child:
                    var (childFixed, childInput) = SplitExpressions(child);

                    if (childFixed is JsonObject f && f.Count > 0)
                        fixedPart[key] = childFixed;

                    if (childInput is { Count: > 0 })
                        input[key] = childInput;

                    break;
                case JsonArray array when HasExpression(array):
                    input[key] = array.DeepClone();
                    break;
                case JsonValue when HasExpression(value):
                    input[key] = value.DeepClone();
                    break;
                default:
                    fixedPart[key] = value?.DeepClone();
                    break;
            }
        }

        return (fixedPart, input.Count > 0 ? input : null);
    }

    /// <summary>
    /// Whether a value holds an expression. Secret references are not expressions.
    /// </summary>
    public static bool HasExpression(JsonNode node) => node switch
    {
        JsonValue v when v.Text() is { } text => ExpressionText(text),
        JsonArray a => a.Any(HasExpression),
        JsonObject o => o.Any(p => HasExpression(p.Value)),
        _ => false
    };

    private static bool ExpressionText(string text)
    {
        var index = text.IndexOf("{{", StringComparison.Ordinal);

        while (index >= 0)
        {
            if (!text.AsSpan(index + 2).TrimStart().StartsWith("secret:", StringComparison.Ordinal))
                return true;

            index = text.IndexOf("{{", index + 2, StringComparison.Ordinal);
        }

        return false;
    }

    /// <summary>
    /// The create request of a workflow, with job and workflow ids from the given maps (placeholders while planning).
    /// </summary>
    public static CreateWorkflowCommand ToCommand(ImportWorkflowSpec spec, Func<string, Guid> jobId, Func<string, Guid> workflowId)
    {
        var inlineJobs = InlineJobs(spec);

        var steps = spec.Steps.Select((s, i) => new CreateWorkflowStepDto
        {
            TempId = s.Key,
            Key = s.Key,
            NodeType = s.NodeType,
            StepName = s.Name,
            JobId = s.NodeType == WorkflowNodeType.Task && s.JobRef != null ? jobId(s.JobRef) : null,
            Order = i,
            Config = InlineJob(s, inlineJobs) is { } inline
                ? WorkflowInlineTasks.Write(ResolveConfig(s.Config, workflowId), new WorkflowInlineTask(inline.WorkerId, inline.JobName))
                : ResolveConfig(s.Config, workflowId),
            Input = InlineJob(s, inlineJobs) is { } inlineJob
                ? WorkflowInlineTasks.MergeUnder(inlineJob.JobData?.ToJsonString(), s.Input)
                : s.Input?.DeepClone(),
            Policy = s.Policy,
            PositionX = s.X,
            PositionY = s.Y,
        }).ToList();

        var edges = spec.Edges.Select((e, i) => new CreateWorkflowEdgeDto
        {
            TempId = $"e{i}",
            SourceTempId = e.From,
            TargetTempId = e.To,
            SourcePort = e.Port,
            Order = i,
        }).ToList();

        return new CreateWorkflowCommand
        {
            Name = spec.Name,
            Description = spec.Description,
            Tags = string.Join(',', spec.Tags),
            IsActive = spec.IsActive,
            CronExpression = spec.Cron,
            TimeZoneId = spec.TimeZoneId,
            OverlapPolicy = spec.OverlapPolicy,
            ScheduleInput = spec.ScheduleInput?.DeepClone(),
            InputSchema = spec.InputSchema?.DeepClone() as JsonObject,
            Notes = spec.Notes?.DeepClone() as JsonArray,
            Steps = steps,
            Edges = edges,
        };
    }

    /// <summary>
    /// The jobs of a workflow that become inline steps instead of jobs of their own: jobs that only run as one step of
    /// it, are not polled by a trigger, and whose worker and job type are known. The job is still created, owned by the
    /// workflow, so that a new import finds it again.
    /// </summary>
    public static Dictionary<string, ImportJobSpec> InlineJobs(ImportWorkflowSpec spec)
    {
        var uses = spec.Steps.Where(s => s.NodeType == WorkflowNodeType.Task && s.JobRef != null).GroupBy(s => s.JobRef, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        var polled = spec.Triggers.Where(t => t.JobRef != null).Select(t => t.JobRef).ToHashSet(StringComparer.Ordinal);

        return spec.Jobs.Where(j => j.StepOnly
                                    && j.Ref != null
                                    && uses.GetValueOrDefault(j.Ref) == 1
                                    && !polled.Contains(j.Ref)
                                    && (j.JobData == null || j.JobData is JsonObject)
                                    && !string.IsNullOrWhiteSpace(j.WorkerId)
                                    && !string.IsNullOrWhiteSpace(j.JobName)
                                    && j.WorkerId.Length <= WorkflowInlineTasks.MaxNameLength
                                    && j.JobName.Length <= WorkflowInlineTasks.MaxNameLength)
                        .DistinctBy(j => j.Ref)
                        .ToDictionary(j => j.Ref, StringComparer.Ordinal);
    }

    private static ImportJobSpec InlineJob(ImportStepSpec step, Dictionary<string, ImportJobSpec> inlineJobs)
        => step.NodeType == WorkflowNodeType.Task && step.JobRef != null ? inlineJobs.GetValueOrDefault(step.JobRef) : null;

    /// <summary>
    /// The errors the API would give when the workflow is saved.
    /// </summary>
    public static List<string> Validate(ImportWorkflowSpec spec)
    {
        var command = ToCommand(spec, _ => Guid.CreateVersion7(), _ => Guid.CreateVersion7());
        var errors = new CreateWorkflowCommandValidator().Validate(command).Errors.Select(e => e.ErrorMessage).Distinct().ToList();

        if (errors.Count == 0 && !command.Steps.ValidateDAG(command.Edges))
            errors.Add("The steps form a cycle.");

        return errors;
    }

    /// <summary>
    /// Checks a workflow and its children. A step the API would refuse becomes a placeholder, with the reason; when that
    /// is not enough the item becomes unsupported.
    /// </summary>
    /// <returns>The errors that remain.</returns>
    public static List<string> Check(ImportWorkflowSpec spec)
    {
        foreach (var child in spec.Children)
        {
            var childErrors = Check(child);

            if (childErrors.Count > 0)
                return [.. childErrors.Select(e => $"{child.Name}: {e}")];
        }

        for (var attempt = 0; attempt < 5; attempt++)
        {
            var errors = Validate(spec);

            if (errors.Count == 0)
                return errors;

            var repaired = false;

            foreach (var error in errors)
            {
                // "Step 'Name', Config.expression: ..."
                var step = spec.Steps.FirstOrDefault(s => error.StartsWith($"Step '{s.Name}',", StringComparison.Ordinal));

                if (step == null || step.NodeType == WorkflowNodeType.Delay && step.Status == ImportItemStatus.NeedsAttention)
                    continue;

                var placeholder = Placeholder(step.Key, step.Name, step.SourceType, $"Could not be converted: {error[(error.IndexOf(',') + 1)..].Trim()}", step.X, step.Y);

                placeholder.Notes.InsertRange(0, step.Notes);

                spec.Steps[spec.Steps.IndexOf(step)] = placeholder;

                // A placeholder has only the "out" port: edges from named ports of the old node follow every outcome now.
                for (var i = 0; i < spec.Edges.Count; i++)
                {
                    if (spec.Edges[i].From == step.Key && spec.Edges[i].Port != null)
                        spec.Edges[i] = spec.Edges[i] with { Port = null };
                }

                if (step.JobRef != null)
                    spec.Jobs.RemoveAll(j => j.Ref == step.JobRef);

                repaired = true;
            }

            if (!repaired)
                return errors;
        }

        return Validate(spec);
    }

    /// <summary>
    /// Places steps without a position in layers, top to bottom: a step goes one layer below the lowest step before it.
    /// </summary>
    public static void Layout(ImportWorkflowSpec spec)
    {
        var depth = new Dictionary<string, int>(StringComparer.Ordinal);

        int Depth(string key, int guard)
        {
            if (depth.TryGetValue(key, out var known))
                return known;

            var parents = spec.Edges.Where(e => e.To == key).Select(e => e.From).ToList();
            var value = guard > spec.Steps.Count || parents.Count == 0 ? 0 : parents.Max(p => Depth(p, guard + 1)) + 1;

            depth[key] = value;

            return value;
        }

        var columns = new Dictionary<int, int>();

        foreach (var step in spec.Steps.Where(s => s.X == null || s.Y == null))
        {
            var layer = Depth(step.Key, 0);
            var column = columns.GetValueOrDefault(layer);

            columns[layer] = column + 1;
            step.X = column * 300;
            step.Y = layer * 150;
        }
    }

    /// <summary>
    /// Whether a workflow or any of its children has a step that needs attention.
    /// </summary>
    public static bool NeedsAttention(ImportWorkflowSpec spec) => spec.Steps.Any(s => s.Status != ImportItemStatus.Converted) || spec.Children.Any(NeedsAttention);

    /// <summary>
    /// The workflows a spec creates, children first.
    /// </summary>
    public static IEnumerable<ImportWorkflowSpec> ChildrenFirst(ImportWorkflowSpec spec) => spec.Children.SelectMany(ChildrenFirst).Append(spec);

    private static JsonObject ResolveConfig(JsonObject config, Func<string, Guid> workflowId)
    {
        if (config == null)
            return null;

        var copy = (JsonObject)config.DeepClone();

        if (copy["workflowRef"]?.Text() is { } reference)
        {
            copy.Remove("workflowRef");
            copy["workflowId"] = workflowId(reference).ToString();
        }

        return copy;
    }
}
