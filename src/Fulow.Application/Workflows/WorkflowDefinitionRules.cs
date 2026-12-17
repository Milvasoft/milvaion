using Fulow.Application.Features.Workflows.CreateWorkflow;
using Fulow.Application.Workflows.Expressions;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fulow.Application.Workflows;

/// <summary>
/// Checks of a workflow definition that are made when it is saved.
/// </summary>
public static class WorkflowDefinitionRules
{
    /// <summary>
    /// Validates keys, configuration, input, policies and ports of the steps.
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

            Check(step, () => ValidateConfig(step, upstreamKeys, edgeList.Count(e => e.TargetTempId == step.TempId)));

            Check(step, () =>
            {
                if (step.Disabled && !WorkflowRunPlanner.CanBeDisabled(step.NodeType))
                    throw new FormatException($"Disabled: A {step.NodeType} chooses or joins paths and cannot be turned off.");
            });

            if (step.NodeType is WorkflowNodeType.SubWorkflow or WorkflowNodeType.ForEach or WorkflowNodeType.Agent or WorkflowNodeType.TryCatch)
                Check(step, () => ValidateInput(step.Input, upstreamKeys));

            if (step.NodeType == WorkflowNodeType.Task)
            {
                Check(step, () => ValidateInput(step.Input, upstreamKeys));
                Check(step, () => ValidatePolicy(step.Policy));
                Check(step, () =>
                {
                    if (Execution.ExecutionControlValidation.CheckRateLimits(step.RateLimits) is { } rateLimitError)
                        throw new FormatException($"RateLimits: {rateLimitError}");
                });
            }
            else if (step.RateLimits is { Count: > 0 })
                Check(step, () => throw new FormatException("RateLimits: Only a Task step sends a job to a worker and spends rate limits."));

            foreach (var edge in edgeList.Where(e => e.SourceTempId == step.TempId))
            {
                Check(step, () => ValidatePort(step, edge.SourcePort));
                Check(step, () => ValidateEdgeConfig(edge));
            }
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

    private static void ValidateConfig(CreateWorkflowStepDto step, HashSet<string> upstreamKeys, int incomingEdges)
    {
        switch (step.NodeType)
        {
            case WorkflowNodeType.Task:
                WorkflowInlineTasks.Validate(step.Config);
                break;

            case WorkflowNodeType.Transform:
                // JSONata, not {{ }} expressions: its object constructors could look like one.
                WorkflowTransform.Validate(step.Config);
                return;

            case WorkflowNodeType.Condition:
                ReadCondition(step.Config?["expression"], "Config.expression");
                break;

            case WorkflowNodeType.Switch:
                ValidateCases(step.Config?["cases"] as JsonArray);
                break;

            case WorkflowNodeType.Merge:
                ValidateMerge(step.Config, incomingEdges);
                break;

            case WorkflowNodeType.Delay:
                ValidateDelay(step.Config);
                break;

            case WorkflowNodeType.WaitForEvent:
                ValidateWaitForEvent(step.Config);
                break;

            case WorkflowNodeType.Approval:
                ValidateApproval(step.Config);
                break;

            case WorkflowNodeType.ForEach:
                WorkflowForEach.Validate(step.Config);
                break;

            case WorkflowNodeType.Agent:
                // No expressions in the configuration: data belongs in the input, and header values may refer to secrets.
                WorkflowAgents.ReadConfig(step.Config);
                return;

            case WorkflowNodeType.KvStore:
                WorkflowKvNodes.Validate(step.Config);
                break;

            case WorkflowNodeType.FileData:
                WorkflowFileNodes.Validate(step.Config);
                break;

            case WorkflowNodeType.Knowledge:
                WorkflowKnowledgeNodes.Validate(step.Config);
                break;

            case WorkflowNodeType.SubWorkflow:
                ReadWorkflowReference(step.Config);

                if (step.Config.ContainsKey("timeoutSeconds"))
                    throw new FormatException("Config.timeoutSeconds: The workflow that runs has its own timeout.");

                break;

            case WorkflowNodeType.TryCatch:
                ValidateTryCatch(step.Config);
                break;

            default:
                throw new FormatException($"NodeType: {step.NodeType} is not supported.");
        }

        // The steps of a body read the run of the body, not the steps around the node: they were checked with the body.
        CheckReferences(WorkflowInlineBody.WithoutBody(step.Config), "Config", upstreamKeys);
    }

    private static void ValidateTryCatch(JsonObject config)
    {
        if (!WorkflowInlineBody.HasBody(config))
            throw new FormatException("Config.body: A TryCatch needs the steps it tries.");

        if (config.Select(p => p.Key).FirstOrDefault(k => k != WorkflowInlineBody.BodyKey) is string extra)
            throw new FormatException($"Config.{extra}: A TryCatch has no such setting.");

        WorkflowInlineBody.Validate(config);
    }

    private static void ValidateCases(JsonArray cases)
    {
        if (cases is not { Count: > 0 })
            throw new FormatException("Config.cases: A Switch needs at least one case.");

        var ports = new HashSet<string>(StringComparer.Ordinal) { WorkflowRunPlanner.DefaultPort };

        for (var i = 0; i < cases.Count; i++)
        {
            var port = ReadText((cases[i] as JsonObject)?["port"]);

            // Ports have the form of keys.
            if (!WorkflowStepKey.IsValid(port))
                throw new FormatException($"Config.cases[{i}].port: Use 1 to 50 lowercase letters, digits and underscores, starting with a letter.");

            if (!ports.Add(port))
                throw new FormatException($"Config.cases[{i}].port: '{port}' is taken.");

            ReadCondition(((JsonObject)cases[i])["expression"], $"Config.cases[{i}].expression");
        }
    }

    private static void ValidateMerge(JsonObject config, int incomingEdges)
    {
        if (config?["mode"] is not JsonNode mode)
            return;

        switch (ReadText(mode))
        {
            case "all" or "any":
                return;

            case "count":
                if (config["count"] is not JsonValue value || value.GetValueKind() != JsonValueKind.Number || !int.TryParse(value.ToString(), out var count) || count < 1 || count > incomingEdges)
                    throw new FormatException($"Config.count: It must be a number from 1 to the number of incoming edges ({incomingEdges}).");

                return;

            default:
                throw new FormatException("Config.mode: Use all, any or count.");
        }
    }

    private static void ValidateDelay(JsonObject config)
    {
        var seconds = config?["seconds"];
        var until = config?["until"];

        if (seconds == null == (until == null))
            throw new FormatException("Config: A Delay needs either seconds or until.");

        if (until != null)
        {
            var text = ReadText(until) ?? throw new FormatException("Config.until: It must be a date or an expression.");

            if (!WorkflowTemplates.Parse(text, "Config.until").HasExpressions && !ExpressionEvaluator.IsDate(text))
                throw new FormatException("Config.until: It must be an ISO 8601 date or an expression.");

            return;
        }

        if (ReadText(seconds) is string template)
        {
            if (!WorkflowTemplates.Parse(template, "Config.seconds").IsSingleExpression)
                throw new FormatException("Config.seconds: It must be a number or exactly one expression.");
        }
        else if (seconds is not JsonValue number || number.GetValueKind() != JsonValueKind.Number || !double.TryParse(number.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value < 0)
            throw new FormatException("Config.seconds: It must be a number that is not negative.");
        else if (value > MaxWaitSeconds)
            throw new FormatException($"Config.seconds: Wait at most {MaxWaitSeconds} seconds (a year).");
    }

    private static void ValidateEdgeConfig(CreateWorkflowEdgeDto edge)
    {
        if (string.IsNullOrWhiteSpace(edge.EdgeConfigJson))
            return;

        try
        {
            using var _ = JsonDocument.Parse(edge.EdgeConfigJson);
        }
        catch (JsonException)
        {
            throw new FormatException($"Edge '{edge.TempId}', EdgeConfigJson: It must be JSON.");
        }
    }

    /// <summary>
    /// Longest wait of a node, in seconds: a year.
    /// </summary>
    public const int MaxWaitSeconds = 366 * 24 * 3600;

    private static void ValidateWaitForEvent(JsonObject config)
    {
        var name = ReadText(config?["eventName"]);

        if (string.IsNullOrWhiteSpace(name) || name.Length > 100 || WorkflowTemplates.Parse(name, "Config.eventName").HasExpressions)
            throw new FormatException("Config.eventName: Name the event: 1 to 100 characters, without expressions.");

        if (config["correlation"] is JsonNode correlation && ReadText(correlation) == null)
            throw new FormatException("Config.correlation: It must be a text or an expression.");

        ValidateTimeout(config);
    }

    /// <summary>
    /// The workflow a SubWorkflow or ForEach step runs, and its version; null for the published one.
    /// </summary>
    /// <exception cref="FormatException">There is none, or it is malformed.</exception>
    public static (Guid WorkflowId, int? Version) ReadWorkflowReference(JsonObject config)
    {
        if (!Guid.TryParse(ReadText(config?["workflowId"]), out var workflowId) || workflowId == Guid.Empty)
            throw new FormatException("Config.workflowId: Name the workflow to run by its id.");

        int? version = null;

        if (config["version"] is JsonNode node)
        {
            if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.Number || !value.TryGetValue<int>(out var number) || number < 1)
                throw new FormatException("Config.version: It must be a version number.");

            version = number;
        }

        return (workflowId, version);
    }

    private static void ValidateApproval(JsonObject config)
    {
        if (string.IsNullOrWhiteSpace(ReadText(config?["title"])))
            throw new FormatException("Config.title: An approval needs a title.");

        if (config["message"] is JsonNode message && ReadText(message) == null)
            throw new FormatException("Config.message: It must be a text.");

        if (config["form"] is JsonNode form)
        {
            if (form is not JsonObject schema)
                throw new FormatException("Config.form: It must be a JSON Schema object.");

            if (WorkflowInputSchema.CheckSchema(schema) is { Count: > 0 } errors)
                throw new FormatException($"Config.form: {string.Join(' ', errors)}");
        }

        var roles = ReadTexts(config["approverRoles"], "Config.approverRoles");
        var allowLink = config["allowLinkDecision"] switch
        {
            null => false,
            JsonValue value when value.GetValueKind() is JsonValueKind.True or JsonValueKind.False => value.GetValue<bool>(),
            _ => throw new FormatException("Config.allowLinkDecision: It must be true or false."),
        };

        var channels = ReadTexts(config["channels"], "Config.channels");

        if (roles.Count == 0 && !allowLink)
            throw new FormatException("Config.approverRoles: Name the roles that may answer, or allow answers through links.");

        // Links are only sent through channels: with no role and no channel nobody could ever answer.
        if (roles.Count == 0 && channels.Count == 0)
            throw new FormatException("Config.channels: Answers through links are sent on channels. Name a channel, or the roles that may answer.");

        ValidateTimeout(config);
    }

    /// <summary>
    /// A list of names.
    /// </summary>
    public static List<string> ReadTexts(JsonNode node, string path)
    {
        if (node == null)
            return [];

        if (node is not JsonArray array || array.Any(i => string.IsNullOrWhiteSpace(ReadText(i)) || ReadText(i).Length > 100))
            throw new FormatException($"{path}: It must be a list of names.");

        return [.. array.Select(i => ReadText(i).Trim())];
    }

    private static void ValidateTimeout(JsonObject config)
    {
        if (config?["timeoutSeconds"] is not JsonNode timeout)
            return;

        if (timeout is not JsonValue value || value.GetValueKind() != JsonValueKind.Number || !value.TryGetValue<int>(out var seconds) || seconds < 1 || seconds > MaxWaitSeconds)
            throw new FormatException($"Config.timeoutSeconds: Use 1 to {MaxWaitSeconds}.");
    }

    private static void ValidatePolicy(WorkflowStepPolicy policy)
    {
        if (policy == null)
            return;

        if (policy.MaxAttempts is < 1 or > 100)
            throw new FormatException("Policy.maxAttempts: Use 1 to 100.");

        if (policy.BackoffSeconds is < 0 or > WorkflowStepPolicy.MaxWaitSeconds)
            throw new FormatException($"Policy.backoffSeconds: Use 0 to {WorkflowStepPolicy.MaxWaitSeconds}.");

        if (policy.MaxBackoffSeconds is < 1 or > WorkflowStepPolicy.MaxWaitSeconds)
            throw new FormatException($"Policy.maxBackoffSeconds: Use 1 to {WorkflowStepPolicy.MaxWaitSeconds}.");

        if (policy.TimeoutSeconds < 1)
            throw new FormatException("Policy.timeoutSeconds: It must be positive.");

        if (!Enum.IsDefined(policy.Backoff))
            throw new FormatException("Policy.backoff: Use fixed or exponential.");

        if (!Enum.IsDefined(policy.RetryOn))
            throw new FormatException("Policy.retryOn: Use any or transient.");
    }

    private static void ValidatePort(CreateWorkflowStepDto step, string port)
    {
        if (string.IsNullOrWhiteSpace(port))
            return;

        List<string> ports = step.NodeType switch
        {
            WorkflowNodeType.Task => [WorkflowRunPlanner.SuccessPort, WorkflowRunPlanner.ErrorPort],
            WorkflowNodeType.Condition => ["true", "false"],
            WorkflowNodeType.Switch => [.. (step.Config?["cases"] as JsonArray ?? []).Select(c => ReadText((c as JsonObject)?["port"])), WorkflowRunPlanner.DefaultPort],
            WorkflowNodeType.WaitForEvent => [WorkflowRunPlanner.ReceivedPort, WorkflowRunPlanner.TimeoutPort],
            WorkflowNodeType.Approval => [WorkflowRunPlanner.ApprovedPort, WorkflowRunPlanner.RejectedPort, WorkflowRunPlanner.TimeoutPort],
            WorkflowNodeType.SubWorkflow or WorkflowNodeType.Agent or WorkflowNodeType.Transform or WorkflowNodeType.KvStore or WorkflowNodeType.FileData or WorkflowNodeType.Knowledge or WorkflowNodeType.TryCatch => [WorkflowRunPlanner.SuccessPort, WorkflowRunPlanner.ErrorPort],
            WorkflowNodeType.ForEach => [WorkflowRunPlanner.DonePort, WorkflowRunPlanner.ErrorPort],
            _ => [WorkflowRunPlanner.OutPort],
        };

        if (!ports.Contains(port.Trim()))
            throw new FormatException($"SourcePort: There is no port '{port}'. Use {string.Join(", ", ports)}.");
    }

    private static string ReadText(JsonNode node) => node is JsonValue value && value.GetValueKind() == JsonValueKind.String ? value.GetValue<string>() : null;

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
