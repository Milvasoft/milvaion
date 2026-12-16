using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// What a ForEach node runs, as it is stored in its step run when it starts: the input of the run of every item.
/// </summary>
public sealed record WorkflowForEachRequest
{
    /// <summary>The input of the run of each item, in the order of the items.</summary>
    public List<JsonNode> Items { get; init; } = [];

    /// <summary>How many runs of items may be active at once.</summary>
    public int Concurrency { get; init; } = WorkflowForEach.DefaultConcurrency;
}

/// <summary>
/// ForEach nodes: a run of a workflow for every item of a list. Each item is a step run of the node with the item's
/// number (from 1) as its iteration; the step run of iteration 0 is the node itself.
/// </summary>
public static class WorkflowForEach
{
    /// <summary>Most items a ForEach node takes.</summary>
    public const int MaxItems = 1000;

    /// <summary>Most runs of items that may be active at once.</summary>
    public const int MaxConcurrency = 50;

    /// <summary>Runs of items active at once when the node does not say.</summary>
    public const int DefaultConcurrency = 5;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Checks the configuration of a ForEach node.
    /// </summary>
    /// <exception cref="FormatException">The configuration is malformed.</exception>
    public static void Validate(JsonObject config)
    {
        // Either the steps inside it (the body) or another workflow runs for every item.
        if (WorkflowInlineBody.HasBody(config))
        {
            if (config.ContainsKey("workflowId") || config.ContainsKey("version"))
                throw new FormatException("Config.workflowId: A ForEach runs either the steps inside it or another workflow, not both.");

            WorkflowInlineBody.Validate(config);
        }
        else
            WorkflowDefinitionRules.ReadWorkflowReference(config);

        if (config["items"] is not JsonValue items || items.GetValueKind() != JsonValueKind.String || !WorkflowTemplates.Parse(items.GetValue<string>(), "Config.items").IsSingleExpression)
            throw new FormatException("Config.items: Give the list as an expression, for example {{ steps.load.result.orders }}.");

        ReadConcurrency(config);

        if (config.ContainsKey("timeoutSeconds"))
            throw new FormatException("Config.timeoutSeconds: The workflow that runs has its own timeout.");
    }

    /// <summary>
    /// How many runs of items may be active at once.
    /// </summary>
    /// <exception cref="FormatException">The value is not a whole number from 1 to <see cref="MaxConcurrency"/>.</exception>
    public static int ReadConcurrency(JsonObject config)
    {
        if (config?["concurrency"] is not JsonNode node)
            return DefaultConcurrency;

        if (node is not JsonValue value || value.GetValueKind() != JsonValueKind.Number || !value.TryGetValue<int>(out var concurrency) || concurrency < 1 || concurrency > MaxConcurrency)
            throw new FormatException($"Config.concurrency: It must be a whole number from 1 to {MaxConcurrency}.");

        return concurrency;
    }

    /// <summary>
    /// Evaluates the items and the input of the run of each item. The input of a step without one is the item itself
    /// when it is an object, and <c>{ "item": item }</c> otherwise.
    /// </summary>
    /// <exception cref="FormatException">The items or an input cannot be evaluated, or the items are not a list.</exception>
    public static WorkflowForEachRequest CreateRequest(JsonObject config, JsonNode stepInput, WorkflowExpressionContext context, DateTime at)
    {
        var items = WorkflowTemplates.Evaluate(config?["items"], "Config.items", context, at) as JsonArray
                    ?? throw new FormatException("Config.items: The expression does not give a list.");

        if (items.Count > MaxItems)
            throw new FormatException($"Config.items: The list has {items.Count} items; a ForEach takes at most {MaxItems}.");

        var inputs = new List<JsonNode>(items.Count);

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];

            if (stepInput == null)
                inputs.Add(item is JsonObject ? item.DeepClone() : new JsonObject { ["item"] = item?.DeepClone() });
            else
                inputs.Add(WorkflowTemplates.Evaluate(stepInput, $"Input (item {i + 1})", context.WithItem(item?.ToJsonString() ?? "null", i), at));
        }

        return new WorkflowForEachRequest { Items = inputs, Concurrency = ReadConcurrency(config) };
    }

    /// <summary>
    /// The stored form of a request.
    /// </summary>
    public static string Serialize(WorkflowForEachRequest request) => JsonSerializer.Serialize(request, _json);

    /// <summary>
    /// A stored request; null when it cannot be read.
    /// </summary>
    public static WorkflowForEachRequest Read(string input)
    {
        try
        {
            return input == null ? null : JsonSerializer.Deserialize<WorkflowForEachRequest>(input, _json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The items to start now: the next ones, as many as the concurrency leaves room for.
    /// </summary>
    /// <param name="request">What the node runs.</param>
    /// <param name="iterations">The step runs of the items started so far.</param>
    /// <returns>Iteration numbers (from 1) with the input of their run.</returns>
    public static List<(int Iteration, JsonNode Input)> GetNext(WorkflowForEachRequest request, IReadOnlyCollection<WorkflowStepRun> iterations)
    {
        var started = iterations.Count == 0 ? 0 : iterations.Max(i => i.Iteration);
        var active = iterations.Count(i => i.Status == WorkflowStepStatus.Running);
        var room = Math.Max(0, request.Concurrency - active);

        return [.. Enumerable.Range(started, Math.Max(0, Math.Min(room, request.Items.Count - started))).Select(i => (i + 1, request.Items[i]))];
    }

    /// <summary>
    /// The outcome of the node when every item has ended, or null while some have not.
    /// </summary>
    /// <remarks>
    /// The result is the list of the results of the items' runs, in the order of the items; an item whose run failed has
    /// null. One failed item fails the node, which then takes its <c>error</c> port with the same result.
    /// </remarks>
    public static WorkflowNodeOutcome Settle(WorkflowForEachRequest request, IReadOnlyCollection<WorkflowStepRun> iterations)
    {
        var ended = iterations.Where(i => i.Status is WorkflowStepStatus.Completed or WorkflowStepStatus.Failed).ToList();

        if (ended.Count < request.Items.Count)
            return null;

        var results = new JsonArray();

        foreach (var iteration in ended.OrderBy(i => i.Iteration))
            results.Add(iteration.Status == WorkflowStepStatus.Completed ? Parse(iteration.Output) : null);

        var at = ended.Count == 0 ? (DateTime?)null : ended.Max(i => i.EndedAt);
        var failed = ended.Where(i => i.Status == WorkflowStepStatus.Failed).OrderBy(i => i.Iteration).ToList();

        if (failed.Count == 0)
            return new WorkflowNodeOutcome(WorkflowStepStatus.Completed, WorkflowRunPlanner.DonePort, at, Result: results.ToJsonString());

        var error = $"{failed.Count} of {request.Items.Count} items failed. Item {failed[0].Iteration}: {failed[0].Error}";

        return new WorkflowNodeOutcome(WorkflowStepStatus.Failed, WorkflowRunPlanner.ErrorPort, at, Error: error.Length > 2000 ? error[..2000] : error, Result: results.ToJsonString());
    }

    private static JsonNode Parse(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return text;
        }
    }
}
