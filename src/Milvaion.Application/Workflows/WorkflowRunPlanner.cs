using Milvaion.Application.Workflows.Expressions;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Workflows;

/// <summary>
/// State of a Task step of a run.
/// </summary>
/// <param name="Status">Step status.</param>
/// <param name="EndTime">When it ended.</param>
/// <param name="Result">What it returned.</param>
/// <param name="Error">Why it failed.</param>
public sealed record WorkflowTaskState(WorkflowStepStatus? Status, DateTime? EndTime = null, string Result = null, string Error = null)
{
    /// <summary>
    /// State of the step of an occurrence.
    /// </summary>
    public static WorkflowTaskState From(JobOccurrence occurrence)
        => new(occurrence.StepStatus, occurrence.EndTime ?? occurrence.LastHeartbeat ?? occurrence.CreatedAt, occurrence.Result, occurrence.Exception);
}

/// <summary>
/// Where a node of a run stands.
/// </summary>
/// <param name="Status">Status.</param>
/// <param name="Port">The output port a completed node took.</param>
/// <param name="At">When it got there.</param>
/// <param name="Blocked">It was skipped because a step it depends on failed.</param>
/// <param name="Error">Why it failed.</param>
public sealed record WorkflowNodeOutcome(WorkflowStepStatus Status, string Port = null, DateTime? At = null, bool Blocked = false, string Error = null, string Result = null, bool PassThrough = false)
{
    /// <summary>
    /// Whether the node is done: completed, failed, skipped or cancelled.
    /// </summary>
    public bool IsFinal => Status is not (WorkflowStepStatus.Pending or WorkflowStepStatus.Running or WorkflowStepStatus.Delayed);
}

/// <summary>
/// What a run can do next.
/// </summary>
public sealed class WorkflowRunPlan
{
    /// <summary>
    /// Nodes that run no job (Condition, Switch, Merge, Delay).
    /// </summary>
    public Dictionary<Guid, WorkflowNodeOutcome> Nodes { get; } = [];

    /// <summary>
    /// Pending Task steps that can start.
    /// </summary>
    public HashSet<Guid> Ready { get; } = [];

    /// <summary>
    /// Pending Task steps that will never start, with the reason.
    /// </summary>
    public Dictionary<Guid, string> Skipped { get; } = [];

    /// <summary>
    /// Steps and nodes that are skipped because a step they depend on failed. A step on a branch that was not taken is
    /// skipped too, but is not here.
    /// </summary>
    public HashSet<Guid> SkippedByFailure { get; } = [];

    /// <summary>
    /// Failed steps (Task, SubWorkflow, ForEach, Agent, TryCatch) whose <c>error</c> port is connected.
    /// </summary>
    public HashSet<Guid> HandledFailures { get; } = [];

    /// <summary>
    /// When the next Delay node is due; null when none is waiting.
    /// </summary>
    public DateTime? WaitingUntil { get; internal set; }

    /// <summary>
    /// Nodes that wait for something outside the run (an event), with when they started to wait.
    /// </summary>
    public Dictionary<Guid, DateTime> Waiting { get; } = [];
}

/// <summary>
/// Works out what a run can do next from its definition and the states of its Task steps.
/// </summary>
/// <remarks>
/// Has no state and no side effects: the same input gives the same plan, so it can be called on every change of a run. For
/// that reason the expressions of a node are evaluated with the time the node became ready as <c>now()</c>.
/// </remarks>
public sealed class WorkflowRunPlanner
{
    /// <summary>Output port of a Task step that completed.</summary>
    public const string SuccessPort = "success";

    /// <summary>Output port of a Task step that failed.</summary>
    public const string ErrorPort = "error";

    /// <summary>Output port of Merge and Delay nodes.</summary>
    public const string OutPort = "out";

    /// <summary>Output port of a WaitForEvent node that got its event.</summary>
    public const string ReceivedPort = "received";

    /// <summary>Output port of an Approval node that was approved.</summary>
    public const string ApprovedPort = "approved";

    /// <summary>Output port of an Approval node that was rejected.</summary>
    public const string RejectedPort = "rejected";

    /// <summary>Output port of a ForEach node whose items are done.</summary>
    public const string DonePort = "done";

    /// <summary>Output port of a node that waited too long.</summary>
    public const string TimeoutPort = "timeout";

    /// <summary>Output port of a Switch node when no case matches.</summary>
    public const string DefaultPort = "default";

    private enum EdgeState
    {
        Pending,
        Active,
        Inactive,
        Blocked
    }

    private readonly IReadOnlyDictionary<Guid, WorkflowStepDefinition> _steps;
    private readonly IReadOnlyDictionary<Guid, WorkflowTaskState> _tasks;
    private readonly ILookup<Guid, WorkflowEdgeDefinition> _incoming;
    private readonly ILookup<Guid, WorkflowEdgeDefinition> _outgoing;
    private readonly DateTime? _startedAt;
    private readonly DateTime _now;
    private readonly WorkflowExpressionContext _context;
    private readonly IReadOnlyDictionary<Guid, WorkflowNodeOutcome> _recorded;
    private readonly Dictionary<Guid, WorkflowNodeOutcome> _outcomes = [];
    private readonly HashSet<Guid> _resolving = [];
    private readonly WorkflowRunPlan _plan = new();

    private WorkflowRunPlanner(Guid runId, DateTime? startedAt, IReadOnlyDictionary<Guid, WorkflowStepDefinition> steps, List<WorkflowEdgeDefinition> edges, IReadOnlyDictionary<Guid, WorkflowTaskState> tasks, DateTime now, string input, IReadOnlyDictionary<Guid, WorkflowNodeOutcome> recorded)
    {
        _recorded = recorded;
        _steps = steps;
        _tasks = tasks;
        _incoming = edges.ToLookup(e => e.TargetStepId);
        _outgoing = edges.ToLookup(e => e.SourceStepId);
        _startedAt = startedAt;
        _now = now;
        // A Task step is read as planned only once it is resolved (as a step before the reader it already is): resolving
        // a later one here would fix it as Pending before the reader completes.
        _context = CreateContext(runId, startedAt, steps, tasks, id => steps.TryGetValue(id, out var step) && step.NodeType == WorkflowNodeType.Task ? _outcomes.GetValueOrDefault(id) : Resolve(id), input);
    }

    /// <summary>
    /// Plans a run.
    /// </summary>
    /// <param name="runId">Id of the run.</param>
    /// <param name="startedAt">When the run started.</param>
    /// <param name="steps">Steps of the run's version of the workflow.</param>
    /// <param name="edges">Edges of the run's version of the workflow.</param>
    /// <param name="tasks">States of the Task steps. A failed step that will be retried must not be Failed here.</param>
    /// <param name="now">Current time (UTC).</param>
    /// <param name="input">Input of the run as JSON; null when it has none.</param>
    /// <param name="recorded">Outcomes of nodes without a job that were recorded before. A completed or failed one is
    /// kept as it is, so that an expression such as <c>now()</c> is not evaluated again with another result.</param>
    public static WorkflowRunPlan Plan(Guid runId,
                                       DateTime? startedAt,
                                       IReadOnlyDictionary<Guid, WorkflowStepDefinition> steps,
                                       List<WorkflowEdgeDefinition> edges,
                                       IReadOnlyDictionary<Guid, WorkflowTaskState> tasks,
                                       DateTime now,
                                       string input = null,
                                       IReadOnlyDictionary<Guid, WorkflowNodeOutcome> recorded = null)
    {
        var planner = new WorkflowRunPlanner(runId, startedAt, steps, edges, tasks, now, input, recorded);

        foreach (var step in steps.Values)
        {
            var outcome = planner.Resolve(step.Id);

            if (step.NodeType != WorkflowNodeType.Task)
                planner._plan.Nodes[step.Id] = outcome;

            if (outcome?.Status == WorkflowStepStatus.Failed && planner.HasErrorEdge(step.Id))
                planner._plan.HandledFailures.Add(step.Id);

            if (outcome is { Status: WorkflowStepStatus.Skipped, Blocked: true })
                planner._plan.SkippedByFailure.Add(step.Id);
        }

        return planner._plan;
    }

    /// <summary>
    /// What expressions of a run can read.
    /// </summary>
    /// <param name="runId">Id of the run.</param>
    /// <param name="startedAt">When the run started.</param>
    /// <param name="steps">Steps of the run's version of the workflow.</param>
    /// <param name="tasks">States of the Task steps.</param>
    /// <param name="node">Outcome of a node that runs no job.</param>
    /// <param name="input">Input of the run as JSON; null when it has none.</param>
    public static WorkflowExpressionContext CreateContext(Guid runId,
                                                          DateTime? startedAt,
                                                          IReadOnlyDictionary<Guid, WorkflowStepDefinition> steps,
                                                          IReadOnlyDictionary<Guid, WorkflowTaskState> tasks,
                                                          Func<Guid, WorkflowNodeOutcome> node,
                                                          string input = null)
    {
        var stepsByKey = steps.Values.Where(s => s.Key != null).DistinctBy(s => s.Key, StringComparer.Ordinal).ToDictionary(s => s.Key, StringComparer.Ordinal);

        return new WorkflowExpressionContext(runId, startedAt, key =>
        {
            if (!stepsByKey.TryGetValue(key, out var step))
                return null;

            // A Task step that has not run yet but will not run (turned off, or on a branch that was not taken) reads as
            // what the plan made of it, not as Pending.
            if (tasks.TryGetValue(step.Id, out var task) && task.Status is not (null or WorkflowStepStatus.Pending))
                return new WorkflowStepData(task.Status, task.Result, WorkflowStepError.GetMessage(task.Error));

            if (node(step.Id) is { } outcome && (task == null || outcome.IsFinal))
                return new WorkflowStepData(outcome.Status, outcome.Result, outcome.Error);

            return task != null ? new WorkflowStepData(task.Status, task.Result, WorkflowStepError.GetMessage(task.Error)) : new WorkflowStepData(null);
        }, input);
    }

    /// <summary>
    /// Whether the node is a condition that reads the status or the error of the step with <paramref name="key"/>. Such a
    /// condition handles the failure of that step.
    /// </summary>
    public static bool ChecksFailureOf(WorkflowStepDefinition step, string key)
    {
        if (step.NodeType is not (WorkflowNodeType.Condition or WorkflowNodeType.Switch))
            return false;

        try
        {
            return WorkflowTemplates.Find(step.Config, "Config").Any(t => t.Template.StepReferences.Any(r => r.Key == key && (r.Field is "status" or "error")));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private WorkflowNodeOutcome Resolve(Guid stepId)
    {
        if (_outcomes.TryGetValue(stepId, out var known))
            return known;

        if (!_steps.TryGetValue(stepId, out var step))
            return null;

        if (step.NodeType != WorkflowNodeType.Task && _recorded != null && _recorded.TryGetValue(stepId, out var recorded) && recorded.Status is WorkflowStepStatus.Completed or WorkflowStepStatus.Failed)
        {
            _outcomes[stepId] = recorded;

            return recorded;
        }

        // A cycle, or an expression that reads a step after its own. It can only wait.
        if (!_resolving.Add(stepId))
            return new WorkflowNodeOutcome(WorkflowStepStatus.Pending);

        var (state, readyAt) = ResolveInput(step);
        var outcome = step.Disabled && CanBeDisabled(step.NodeType)
            ? ResolveDisabled(step, state, readyAt)
            : step.NodeType == WorkflowNodeType.Task ? ResolveTask(step, state) : ResolveNode(step, state, readyAt);

        _resolving.Remove(stepId);
        _outcomes[stepId] = outcome;

        return outcome;
    }

    /// <summary>
    /// Whether a node of this type can be turned off. Conditions, switches and merges choose or join paths, so turning
    /// them off would leave no answer to which path the run takes.
    /// </summary>
    public static bool CanBeDisabled(WorkflowNodeType nodeType) => nodeType is not (WorkflowNodeType.Condition or WorkflowNodeType.Switch or WorkflowNodeType.Merge);

    /// <summary>
    /// A step that is turned off: once the run reaches it, it is skipped and its success path is taken, as if it had
    /// succeeded without a result. Reached by a branch that was not taken, or after a failure, it is skipped as any step.
    /// </summary>
    private WorkflowNodeOutcome ResolveDisabled(WorkflowStepDefinition step, EdgeState state, DateTime? readyAt)
    {
        switch (state)
        {
            case EdgeState.Active:
                var at = readyAt ?? _now;

                if (step.NodeType == WorkflowNodeType.Task)
                {
                    if (_tasks.TryGetValue(step.Id, out var task) && task.Status is { } status && status != WorkflowStepStatus.Pending)
                        return new WorkflowNodeOutcome(status, SuccessPort, task.EndTime ?? at, Error: task.Error, PassThrough: status == WorkflowStepStatus.Skipped);

                    _plan.Skipped[step.Id] = DisabledReason;
                }

                return new WorkflowNodeOutcome(WorkflowStepStatus.Skipped, At: at, Error: DisabledReason, PassThrough: true);

            case EdgeState.Inactive or EdgeState.Blocked:
                return step.NodeType == WorkflowNodeType.Task
                    ? ResolveTask(step, state)
                    : new WorkflowNodeOutcome(WorkflowStepStatus.Skipped, At: readyAt, Blocked: state == EdgeState.Blocked);

            default:
                return new WorkflowNodeOutcome(WorkflowStepStatus.Pending);
        }
    }

    /// <summary>Why a step that is turned off did not run.</summary>
    public const string DisabledReason = "Skipped because the step is turned off.";

    private WorkflowNodeOutcome ResolveTask(WorkflowStepDefinition step, EdgeState state)
    {
        if (!_tasks.TryGetValue(step.Id, out var task) || task.Status == null)
            return new WorkflowNodeOutcome(WorkflowStepStatus.Pending);

        if (task.Status != WorkflowStepStatus.Pending)
            return new WorkflowNodeOutcome(task.Status.Value, SuccessPort, task.EndTime, task.Status == WorkflowStepStatus.Skipped && state == EdgeState.Blocked, task.Error);

        switch (state)
        {
            case EdgeState.Active:
                _plan.Ready.Add(step.Id);
                return new WorkflowNodeOutcome(WorkflowStepStatus.Pending);

            case EdgeState.Inactive:
                _plan.Skipped[step.Id] = "Skipped because its branch was not taken.";
                return new WorkflowNodeOutcome(WorkflowStepStatus.Skipped, At: _now);

            case EdgeState.Blocked:
                _plan.Skipped[step.Id] = "Skipped because a step it depends on failed.";
                return new WorkflowNodeOutcome(WorkflowStepStatus.Skipped, At: _now, Blocked: true);

            default:
                return new WorkflowNodeOutcome(WorkflowStepStatus.Pending);
        }
    }

    private WorkflowNodeOutcome ResolveNode(WorkflowStepDefinition step, EdgeState state, DateTime? readyAt)
    {
        if (state != EdgeState.Active)
            return new WorkflowNodeOutcome(state == EdgeState.Pending ? WorkflowStepStatus.Pending : WorkflowStepStatus.Skipped, At: readyAt, Blocked: state == EdgeState.Blocked);

        var at = readyAt ?? _now;

        try
        {
            switch (step.NodeType)
            {
                case WorkflowNodeType.Condition:
                    return Completed(EvaluateCondition(step.Config?["expression"], "Config.expression", at) ? "true" : "false", at);

                case WorkflowNodeType.Switch:
                    return Completed(EvaluateSwitch(step, at), at);

                case WorkflowNodeType.Merge:
                    return Completed(OutPort, at);

                case WorkflowNodeType.Transform:
                    return new WorkflowNodeOutcome(WorkflowStepStatus.Completed, SuccessPort, at, Result: RunTransform(step));

                case WorkflowNodeType.WaitForEvent or WorkflowNodeType.Approval or WorkflowNodeType.SubWorkflow or WorkflowNodeType.ForEach or WorkflowNodeType.Agent or WorkflowNodeType.KvStore or WorkflowNodeType.FileData or WorkflowNodeType.Knowledge or WorkflowNodeType.TryCatch:
                    _plan.Waiting[step.Id] = at;

                    // A run started by a step has the timeout of its own workflow.
                    if (step.NodeType is WorkflowNodeType.WaitForEvent or WorkflowNodeType.Approval && ReadTimeoutSeconds(step.Config) is int timeout)
                    {
                        var expires = at.AddSeconds(timeout);

                        if (expires <= _now)
                            return Completed(TimeoutPort, expires);

                        if (_plan.WaitingUntil == null || expires < _plan.WaitingUntil)
                            _plan.WaitingUntil = expires;
                    }

                    return new WorkflowNodeOutcome(WorkflowStepStatus.Running, At: at);

                case WorkflowNodeType.Delay:
                    var due = EvaluateDelay(step, at);

                    // A date in the past does not move the run back in time: the node completes when it was reached.
                    if (due <= _now)
                        return Completed(OutPort, due > at ? due : at);

                    if (_plan.WaitingUntil == null || due < _plan.WaitingUntil)
                        _plan.WaitingUntil = due;

                    // Reached and waiting: Delayed, so it is told apart from a node the run has not reached.
                    return new WorkflowNodeOutcome(WorkflowStepStatus.Delayed, At: at);

                default:
                    throw new FormatException($"NodeType: {step.NodeType} is not supported.");
            }
        }
        catch (Exception ex) when (ex is FormatException or InvalidOperationException)
        {
            // InvalidOperationException: text in the data that is not valid Unicode.
            return new WorkflowNodeOutcome(WorkflowStepStatus.Failed, At: at, Error: $"Step '{step.StepName}' failed: {ex.Message}");
        }

        static WorkflowNodeOutcome Completed(string port, DateTime at) => new(WorkflowStepStatus.Completed, port, at);
    }

    #region Edges

    /// <summary>
    /// What the incoming edges of a step add up to, and since when.
    /// </summary>
    private (EdgeState State, DateTime? At) ResolveInput(WorkflowStepDefinition step)
    {
        var edges = _incoming[step.Id].Select(e => ResolveEdge(e, step)).ToList();

        if (edges.Count == 0)
            return (EdgeState.Active, _startedAt);

        var activeTimes = edges.Where(e => e.State == EdgeState.Active).Select(e => e.At ?? _now).Order().ToList();
        var pending = edges.Count(e => e.State == EdgeState.Pending);

        // Merge nodes that do not wait for every branch: a failed branch is only one that will not arrive.
        if (step.NodeType == WorkflowNodeType.Merge && ReadMergeCount(step.Config) is int required)
        {
            if (activeTimes.Count >= required)
                return (EdgeState.Active, activeTimes[required - 1]);

            if (activeTimes.Count + pending >= required)
                return (EdgeState.Pending, null);

            return (edges.Any(e => e.State == EdgeState.Blocked) ? EdgeState.Blocked : EdgeState.Inactive, null);
        }

        if (edges.Any(e => e.State == EdgeState.Blocked))
            return (EdgeState.Blocked, null);

        if (pending > 0)
            return (EdgeState.Pending, null);

        return activeTimes.Count > 0 ? (EdgeState.Active, activeTimes[^1]) : (EdgeState.Inactive, null);
    }

    private (EdgeState State, DateTime? At) ResolveEdge(WorkflowEdgeDefinition edge, WorkflowStepDefinition target)
    {
        var source = Resolve(edge.SourceStepId);

        switch (source?.Status)
        {
            case WorkflowStepStatus.Completed:
                var taken = string.IsNullOrWhiteSpace(edge.SourcePort) || edge.SourcePort == source.Port;

                return (taken ? EdgeState.Active : EdgeState.Inactive, source.At);

            case WorkflowStepStatus.Skipped when source.PassThrough:
                // A step that is turned off: its success paths go on, its error, timeout and rejection paths do not.
                var passes = string.IsNullOrWhiteSpace(edge.SourcePort) || edge.SourcePort is not (ErrorPort or TimeoutPort or RejectedPort);

                return (passes ? EdgeState.Active : EdgeState.Inactive, source.At);

            case WorkflowStepStatus.Skipped:
                return (source.Blocked ? EdgeState.Blocked : EdgeState.Inactive, source.At);

            case WorkflowStepStatus.Failed:
                var sourceStep = _steps[edge.SourceStepId];

                if (edge.SourcePort == ErrorPort || ChecksFailureOf(target, sourceStep.Key))
                    return (EdgeState.Active, source.At);

                return (HasErrorEdge(sourceStep.Id) ? EdgeState.Inactive : EdgeState.Blocked, source.At);

            default:
                return (EdgeState.Pending, null);
        }
    }

    private bool HasErrorEdge(Guid stepId) => _steps[stepId].NodeType is WorkflowNodeType.Task or WorkflowNodeType.SubWorkflow or WorkflowNodeType.ForEach or WorkflowNodeType.Agent or WorkflowNodeType.Transform or WorkflowNodeType.KvStore or WorkflowNodeType.FileData or WorkflowNodeType.Knowledge or WorkflowNodeType.TryCatch && _outgoing[stepId].Any(e => e.SourcePort == ErrorPort);

    #endregion

    #region Nodes

    /// <summary>
    /// How many branches a Merge node waits for; null when it waits for all of them.
    /// </summary>
    private static int? ReadMergeCount(JsonObject config) => (config?["mode"] as JsonValue)?.ToString() switch
    {
        "any" => 1,
        "count" when config["count"] is JsonValue count && count.GetValueKind() == JsonValueKind.Number && count.TryGetValue<int>(out var number) && number > 0 => number,
        _ => null,
    };

    /// <summary>
    /// The timeout of a waiting node; null when it waits for ever.
    /// </summary>
    public static int? ReadTimeoutSeconds(JsonObject config)
        => config?["timeoutSeconds"] is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<int>(out var seconds) && seconds > 0 ? seconds : null;

    private bool EvaluateCondition(JsonNode expression, string path, DateTime at)
    {
        var value = WorkflowTemplates.Evaluate(WorkflowDefinitionRules.ReadCondition(expression, path), path, _context, at);

        return value?.GetValueKind() switch
        {
            null or JsonValueKind.False => false,
            JsonValueKind.True => true,
            _ => throw new FormatException($"{path}: The expression gave a value that is not true or false."),
        };
    }

    private string EvaluateSwitch(WorkflowStepDefinition step, DateTime at)
    {
        if (step.Config?["cases"] is not JsonArray cases)
            throw new FormatException("Config.cases: It must be a list.");

        for (var i = 0; i < cases.Count; i++)
        {
            if (cases[i] is not JsonObject item || (item["port"] as JsonValue)?.ToString() is not string port)
                throw new FormatException($"Config.cases[{i}]: It must have a port and an expression.");

            if (EvaluateCondition(item["expression"], $"Config.cases[{i}].expression", at))
                return port;
        }

        return DefaultPort;
    }

    /// <summary>
    /// Runs a Transform node against the steps before it. Its result is recorded when it completes, so it is evaluated once.
    /// </summary>
    private string RunTransform(WorkflowStepDefinition step)
    {
        var ancestors = new HashSet<Guid>();
        var pending = new Stack<Guid>([step.Id]);

        while (pending.Count > 0)
        {
            foreach (var edge in _incoming[pending.Pop()])
            {
                if (ancestors.Add(edge.SourceStepId))
                    pending.Push(edge.SourceStepId);
            }
        }

        var keys = ancestors.Select(id => _steps.GetValueOrDefault(id)?.Key).Where(k => !string.IsNullOrWhiteSpace(k));
        var document = _context.For(keys).GetRawText();

        return WorkflowTransform.Run(step.Config, document);
    }

    private DateTime EvaluateDelay(WorkflowStepDefinition step, DateTime at)
    {
        try
        {
            if (step.Config?["until"] is JsonNode until)
            {
                var value = WorkflowTemplates.Evaluate(until, "Config.until", _context, at);

                return ExpressionEvaluator.ParseDate(value is JsonValue text && text.GetValueKind() == JsonValueKind.String ? text.GetValue<string>() : null, 0).UtcDateTime;
            }

            var seconds = WorkflowTemplates.Evaluate(step.Config?["seconds"], "Config.seconds", _context, at);

            if (seconds is not JsonValue || !double.TryParse(seconds.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) || !double.IsFinite(number) || number < 0)
                throw new FormatException("Config.seconds: It must be a number that is not negative.");

            return at.AddSeconds(number);
        }
        catch (ExpressionException)
        {
            throw new FormatException("Config.until: It must be an ISO 8601 date.");
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new FormatException("Config.seconds: The time is out of range.");
        }
    }

    #endregion
}
