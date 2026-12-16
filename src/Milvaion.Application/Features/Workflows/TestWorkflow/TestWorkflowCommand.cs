using FluentValidation;
using Milvaion.Application.Dtos.WorkflowDtos;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Application.Workflows;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows.TestWorkflow;

/// <summary>
/// Runs the draft of a workflow from the editor, before it is published: the whole draft, or one step of it. The run
/// carries a copy of the draft, so editing on does not change it, and published runs, schedules and triggers are not
/// affected. A workflow without a draft runs its published definition.
/// </summary>
public record TestWorkflowCommand : ICommand<TriggerWorkflowResponse>
{
    /// <summary>
    /// Workflow to test.
    /// </summary>
    public Guid WorkflowId { get; set; }

    /// <summary>
    /// Key of the step to test alone (the key, since the editor's new steps get their ids only when saved). The steps
    /// before it keep their results from their last completed run, and run only when they have none; the steps after it
    /// do not run. Null runs the whole draft.
    /// </summary>
    public string StepKey { get; set; }

    /// <summary>
    /// Input of the run. Checked against the draft's input schema.
    /// </summary>
    [LogMasked]
    public JsonNode Input { get; set; }

    /// <summary>
    /// Pinned outputs, by step key: a step with one does not run in the test; it completes at once with the pinned data
    /// as its result, through its usual port. Pins only ever apply to test runs. Conditions and switches choose a path
    /// and cannot be pinned.
    /// </summary>
    [LogMasked]
    public Dictionary<string, JsonNode> PinnedOutputs { get; set; }

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(TestWorkflowCommand)} {{ WorkflowId = {WorkflowId}, StepKey = {StepKey} }}";
}

/// <summary>
/// Validator for <see cref="TestWorkflowCommand"/>.
/// </summary>
public sealed class TestWorkflowCommandValidator : AbstractValidator<TestWorkflowCommand>
{
    /// <inheritdoc cref="TestWorkflowCommandValidator"/>
    public TestWorkflowCommandValidator()
    {
        RuleFor(x => x.WorkflowId).NotEmpty();
    }
}

/// <summary>
/// Handles test runs.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.TriggerWorkflow)]
public record TestWorkflowCommandHandler(IMilvaionRepositoryBase<Workflow> WorkflowRepository,
                                         IMilvaionRepositoryBase<WorkflowRun> RunRepository,
                                         IMilvaionRepositoryBase<JobOccurrence> OccurrenceRepository,
                                         IMilvaionRepositoryBase<ScheduledJob> JobRepository,
                                         IWorkflowEngineSignal EngineSignal = null) : IInterceptable, ICommandHandler<TestWorkflowCommand, TriggerWorkflowResponse>
{
    /// <inheritdoc/>
    public async Task<Response<TriggerWorkflowResponse>> Handle(TestWorkflowCommand request, CancellationToken cancellationToken)
    {
        var workflow = await WorkflowRepository.GetByIdAsync(request.WorkflowId, projection: Workflow.Projections.Detail, cancellationToken: cancellationToken);

        if (workflow == null)
            return Error("Workflow not found.");

        var draft = workflow.DraftDefinition ?? workflow.Definition;

        if (draft?.Steps is not { Count: > 0 })
            return Error("The workflow has no steps to test.");

        WorkflowUpgrader.Upgrade(draft);

        var step = string.IsNullOrWhiteSpace(request.StepKey) ? null : draft.Steps.Find(s => s.Key == request.StepKey);

        if (!string.IsNullOrWhiteSpace(request.StepKey) && step == null)
            return Error($"The draft has no step '{request.StepKey}'. Save the workflow and try again.");

        var definition = step != null ? UpTo(draft, step.Id) : draft;

        var jobIds = WorkflowInlineBody.Flatten(definition.Steps).Where(s => s.JobId.HasValue).Select(s => s.JobId.Value).Distinct().ToList();
        var existingJobs = (await JobRepository.GetAllAsync(j => jobIds.Contains(j.Id), projection: j => new ScheduledJob { Id = j.Id }, cancellationToken: cancellationToken)).Select(j => j.Id);

        var errors = WorkflowVersioning.Validate(definition, existingJobs);

        if (errors.Count > 0)
            return Error(string.Join(' ', errors));

        var inputErrors = WorkflowInputSchema.Validate(definition.InputSchema, request.Input);

        if (inputErrors.Count > 0)
            return Error($"The input is not valid. {string.Join(' ', inputErrors)}");

        var now = DateTime.UtcNow;
        var run = WorkflowRunFactory.Create(workflow, definition, workflow.Version, step != null ? $"Test of step {step.StepName}" : "Test run", now, await JobRepository.GetJobNamesAsync(definition, cancellationToken));

        run.IsTest = true;
        run.TestDefinition = definition;
        run.Input = request.Input?.ToJsonString();

        if (step != null)
            await KeepResultsAsync(run, definition, step.Id, cancellationToken);

        var pinError = ApplyPins(run, definition, request.PinnedOutputs, step?.Id, now);

        if (pinError != null)
            return Error(pinError);

        await RunRepository.AddAsync(run, cancellationToken: cancellationToken);

        if (EngineSignal != null)
            await EngineSignal.WakeAsync(cancellationToken);

        return Response<TriggerWorkflowResponse>.Success(new TriggerWorkflowResponse { Id = run.Id }, "The test run started.");
    }

    /// <summary>Largest pinned output of a step, as JSON text.</summary>
    public const int MaxPinnedOutputLength = 256 * 1024;

    /// <summary>
    /// Completes the pinned steps of a test run with their pinned output before it starts. The step being tested alone
    /// runs even when it is pinned: testing it is the point. Pins of steps the test does not hold are ignored.
    /// </summary>
    /// <returns>Why the pins cannot be used, or null.</returns>
    internal static string ApplyPins(WorkflowRun run, WorkflowDefinition definition, Dictionary<string, JsonNode> pins, Guid? testedStepId, DateTime now)
    {
        foreach (var (key, output) in pins ?? [])
        {
            if (definition.Steps.Find(s => s.Key == key) is not { } pinned || pinned.Id == testedStepId)
                continue;

            var port = PinnedPort(pinned.NodeType);

            if (port == null)
                return $"Step '{pinned.StepName}' chooses a path and cannot be pinned.";

            var text = output?.ToJsonString() ?? "null";

            if (text.Length > MaxPinnedOutputLength)
                return $"The pinned output of step '{pinned.StepName}' is longer than {MaxPinnedOutputLength / 1024} KB.";

            if (pinned.NodeType == WorkflowNodeType.Task)
            {
                if (run.StepOccurrences.Find(o => o.WorkflowStepId == pinned.Id) is not { } occurrence)
                    continue;

                occurrence.Status = JobOccurrenceStatus.Completed;
                occurrence.StepStatus = WorkflowStepStatus.Completed;
                occurrence.StartTime = now;
                occurrence.EndTime = now;
                occurrence.DurationMs = 0;
                occurrence.Result = text;
                occurrence.Exception = null;
                occurrence.ReusedFromOccurrenceId = null;

                continue;
            }

            run.StepRuns.Add(new WorkflowStepRun
            {
                Id = Guid.CreateVersion7(),
                ProjectId = run.ProjectId,
                RunId = run.Id,
                StepId = pinned.Id,
                StepKey = pinned.Key,
                NodeType = pinned.NodeType,
                Iteration = 0,
                Status = WorkflowStepStatus.Completed,
                Port = port,
                Output = text,
                StartedAt = now,
                EndedAt = now,
                UpdatedAt = now,
            });
        }

        return null;
    }

    /// <summary>
    /// The port a pinned step of the type takes: its usual outcome. Null for the types that cannot be pinned.
    /// </summary>
    public static string PinnedPort(WorkflowNodeType nodeType) => nodeType switch
    {
        WorkflowNodeType.Condition or WorkflowNodeType.Switch => null,
        WorkflowNodeType.Merge or WorkflowNodeType.Delay => WorkflowRunPlanner.OutPort,
        WorkflowNodeType.WaitForEvent => WorkflowRunPlanner.ReceivedPort,
        WorkflowNodeType.Approval => WorkflowRunPlanner.ApprovedPort,
        WorkflowNodeType.ForEach => WorkflowRunPlanner.DonePort,
        _ => WorkflowRunPlanner.SuccessPort,
    };

    /// <summary>
    /// The step and every step it depends on, with the edges between them: what a test of the step needs to run.
    /// </summary>
    internal static WorkflowDefinition UpTo(WorkflowDefinition definition, Guid stepId)
    {
        var sources = definition.Edges.ToLookup(e => e.TargetStepId, e => e.SourceStepId);
        var needed = new HashSet<Guid>();
        var queue = new Queue<Guid>([stepId]);

        while (queue.TryDequeue(out var id))
        {
            if (!needed.Add(id))
                continue;

            foreach (var source in sources[id])
                queue.Enqueue(source);
        }

        return new WorkflowDefinition
        {
            SchemaVersion = definition.SchemaVersion,
            InputSchema = definition.InputSchema,
            Steps = definition.Steps.Where(s => needed.Contains(s.Id)).ToList(),
            Edges = definition.Edges.Where(e => needed.Contains(e.SourceStepId) && needed.Contains(e.TargetStepId)).ToList(),
        };
    }

    /// <summary>
    /// The steps before the tested one keep what they did in the workflow's last finished run that ran them.
    /// </summary>
    private async Task KeepResultsAsync(WorkflowRun run, WorkflowDefinition definition, Guid stepId, CancellationToken cancellationToken)
    {
        var stepIds = definition.Steps.Where(s => s.Id != stepId).Select(s => s.Id).ToList();

        if (stepIds.Count == 0)
            return;

        // The latest occurrence of each step, from any run of the workflow.
        var occurrences = (await OccurrenceRepository.GetAllAsync(o => o.WorkflowRunId != null
                                                                       && o.WorkflowStepId != null
                                                                       && stepIds.Contains(o.WorkflowStepId.Value)
                                                                       && o.StepStatus == WorkflowStepStatus.Completed,
                                                                  projection: o => o,
                                                                  cancellationToken: cancellationToken))
                          .GroupBy(o => o.WorkflowStepId.Value)
                          .ToDictionary(g => g.Key, g => g.OrderBy(o => o.EndTime ?? o.StartTime ?? o.CreatedAt).Last());

        var kept = WorkflowRunFactory.GetKeptSteps(definition, occurrences, stepId);

        foreach (var occurrence in run.StepOccurrences.Where(o => kept.Contains(o.WorkflowStepId.Value)))
        {
            var source = occurrences[occurrence.WorkflowStepId.Value];

            occurrence.ReusedFromOccurrenceId = source.ReusedFromOccurrenceId ?? source.Id;
            occurrence.JobName = source.JobName;
            occurrence.JobDisplayName = source.JobDisplayName;
            occurrence.JobVersion = source.JobVersion;
            occurrence.WorkerId = source.WorkerId;
            occurrence.Status = source.Status;
            occurrence.StepStatus = source.StepStatus;
            occurrence.StartTime = source.StartTime;
            occurrence.EndTime = source.EndTime;
            occurrence.DurationMs = source.DurationMs;
            occurrence.Result = source.Result;
            occurrence.Exception = source.Exception;
        }
    }

    private static Response<TriggerWorkflowResponse> Error(string message) => Response<TriggerWorkflowResponse>.Error(default, message);
}
