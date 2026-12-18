using MediatR;
using Fulow.Application.Features.Dashboard.GetDashboard;
using Fulow.Application.Features.Workers.DeleteWorker;
using Fulow.Application.Features.Workers.GetWorkerDetail;
using Fulow.Application.Features.Workers.GetWorkerList;
using Fulow.Application.Features.Workflows.CancelWorkflow;
using Fulow.Application.Features.Workflows.RerunWorkflow;
using Fulow.Application.Features.Workflows.WorkflowEvents;
using Fulow.Application.Features.Workflows.RescheduleWorkflowRun;
using Fulow.Application.Features.Workflows.CreateWorkflow;
using Fulow.Application.Features.Workflows.DeleteWorkflow;
using Fulow.Application.Features.Workflows.GetWorkflowDetail;
using Fulow.Application.Features.Workflows.GetWorkflowList;
using Fulow.Application.Features.Workflows.GetWorkflowRunAnalysis;
using Fulow.Application.Features.Workflows.GetWorkflowRunList;
using Fulow.Application.Features.Workflows.TriggerWorkflow;
using Fulow.Application.Features.Workflows.UpdateWorkflow;
using Fulow.Application.Features.Workflows.ValidateWorkflow;
using Milvasoft.Fulow.Sdk.Domain.Enums;
using Milvasoft.Fulow.Sdk.Domain.JsonModels;
using Milvasoft.Types.Structs;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text.Json.Nodes;

namespace Fulow.Api.Mcp;

/// <summary>
/// MCP tools covering workers, workflows and the overall health of the installation.
/// </summary>
[McpServerToolType]
public class FulowOpsTools(IMediator mediator, McpPermissionGuard guard)
{
    private readonly IMediator _mediator = mediator;
    private readonly McpPermissionGuard _guard = guard;

    /// <summary>
    /// Shared by create_workflow and update_workflow so both tools explain the limit the same way.
    /// </summary>
    internal const string MaxRetryAfterDescription = "How many times each step may defer itself by throwing a retry-after error (RetryAfterException / RetryAfterError in the SDKs) within one run. Every deferral reruns the step at the time the job asked for; once a step has deferred this many times, its next deferral is treated as an ordinary step failure (maxStepRetries, then failureStrategy, decide whether the run fails). Counted per step and run, separately from maxStepRetries. Raise it for steps that wait on an external rate limit or a long delay. 0 or more; 0 means the first deferral fails the step.";

    private const int _maxPageSize = 100;

    /// <summary>
    /// Gets dashboard statistics for the installation.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns>Job counts, execution status counts, throughput and worker health.</returns>
    [McpServerTool(Name = "get_overview", ReadOnly = true)]
    [Description("Gets a high level snapshot of the Fulow installation: job counts, execution status counts, throughput and worker health. Good first call when asked how things are doing.")]
    public async Task<object> GetOverviewAsync(CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.ScheduledJobManagement.List);

        var response = await _mediator.Send(new GetDashboardQuery(), cancellationToken);

        return response.Data;
    }

    /// <summary>
    /// Gets workers with their heartbeat status and executable job types.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <returns>Worker list.</returns>
    [McpServerTool(Name = "list_workers", ReadOnly = true)]
    [Description("Lists every worker with its status, heartbeat and the job types it can execute (jobNames). Use it to find which worker runs a job type, e.g. an HTTP worker for HttpRequestSenderJob, or whether a worker is alive. The list is short on purpose; get_worker gives a worker's job data and result schemas, instances and resource use.")]
    public async Task<object> ListWorkersAsync(CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkerManagement.List);

        var response = await _mediator.Send(new GetWorkerListQuery(), cancellationToken);

        // The full records carry every job type's schemas; a few workers ran past what an AI client reads in one result,
        // so the workers after the cut looked missing.
        return new
        {
            workers = (response.Data ?? []).Select(w => new
            {
                w.WorkerId,
                w.Status,
                w.LastHeartbeat,
                w.JobNames,
                w.CurrentJobs,
                w.MaxParallelJobs,
                instances = w.Instances?.Count ?? 0,
                w.ConnectsThrough,
                w.Version,
            }),
        };
    }

    /// <summary>
    /// Gets workflows.
    /// </summary>
    /// <param name="searchTerm">Free text search over workflow names.</param>
    /// <param name="pageNumber">Page number, starting at 1.</param>
    /// <param name="pageSize">Results per page, capped at <see cref="_maxPageSize"/>.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>Paged workflow list with the total count.</returns>
    [McpServerTool(Name = "list_workflows", ReadOnly = true)]
    [Description("Lists workflows - multi step job pipelines with branching. Use this to find a workflow's id.")]
    public async Task<object> ListWorkflowsAsync(
        [Description("Optional free text search over workflow names.")] string searchTerm = null,
        [Description("Page number, starting at 1.")] int pageNumber = 1,
        [Description("Results per page. Maximum 100.")] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.List);

        var response = await _mediator.Send(new GetWorkflowListQuery
        {
            SearchTerm = searchTerm,
            PageNumber = pageNumber < 1 ? 1 : pageNumber,
            RowCount = Math.Clamp(pageSize, 1, _maxPageSize),
            // Same ordering the dashboard uses, so the model and the user see the same list.
            Sorting = new SortRequest { SortBy = nameof(Workflow.Id), Type = SortType.Desc }
        }, cancellationToken);

        return new
        {
            totalCount = response.TotalDataCount,
            pageNumber,
            workflows = response.Data
        };
    }

    /// <summary>
    /// Gets workflow runs, optionally for a single workflow.
    /// </summary>
    /// <param name="workflowId">Workflow id to filter runs for. Null lists runs across all workflows.</param>
    /// <param name="pageNumber">Page number, starting at 1.</param>
    /// <param name="pageSize">Results per page, capped at <see cref="_maxPageSize"/>.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>Paged workflow run list with the total count.</returns>
    [McpServerTool(Name = "list_workflow_runs", ReadOnly = true)]
    [Description("Lists workflow runs with their status, so you can see which pipelines completed, failed or are still going.")]
    public async Task<object> ListWorkflowRunsAsync(
        [Description("Optional workflow GUID id to list runs for. Omit to list runs across all workflows.")] Guid? workflowId = null,
        [Description("Page number, starting at 1.")] int pageNumber = 1,
        [Description("Results per page. Maximum 100.")] int pageSize = 20,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.List);

        var response = await _mediator.Send(new GetWorkflowRunListQuery
        {
            WorkflowId = workflowId,
            PageNumber = pageNumber < 1 ? 1 : pageNumber,
            RowCount = Math.Clamp(pageSize, 1, _maxPageSize),
            Sorting = new SortRequest { SortBy = nameof(WorkflowRun.Id), Type = SortType.Desc }
        }, cancellationToken);

        return new
        {
            totalCount = response.TotalDataCount,
            pageNumber,
            runs = response.Data
        };
    }

    /// <summary>
    /// Triggers a workflow run immediately.
    /// </summary>
    /// <param name="workflowId">Workflow id to trigger.</param>
    /// <param name="reason">Trigger reason, recorded against the run alongside the calling credential.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>The created workflow run.</returns>
    /// <exception cref="McpException">Thrown when the workflow could not be triggered.</exception>
    [McpServerTool(Name = "trigger_workflow")]
    [Description("Starts a workflow run, right away or once at a given time (executeAt). This has real side effects in production - confirm with the user before calling it. Requires the workflow trigger permission.")]
    public async Task<object> TriggerWorkflowAsync(
        [Description("The workflow's GUID id.")] Guid workflowId,
        [Description("Why the workflow is being triggered. Recorded against the run.")] string reason = null,
        [Description("UTC time to start the run at, ISO 8601. Omit to start it right away. A scheduled run can be moved with reschedule_workflow_run or cancelled with cancel_workflow_run until it starts.")] DateTime? executeAt = null,
        [Description("Per-step job data for this run: step id (GUID) to a JSON object string. Overrides the step's and job's data.")] Dictionary<Guid, string> stepJobData = null,
        [Description("Input of the run. Must match the workflow's inputSchema (see get_workflow).")] JsonNode input = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Trigger);

        var response = await _mediator.Send(new TriggerWorkflowCommand
        {
            WorkflowId = workflowId,
            ExecuteAt = executeAt,
            StepJobData = stepJobData,
            Input = input,
            // Attributing the trigger matters: someone reading the history later needs to know a machine did it.
            Reason = string.IsNullOrWhiteSpace(reason)
                ? $"Triggered via MCP by {_guard.CallerName}"
                : $"{reason} (via MCP by {_guard.CallerName})"
        }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "Failed to trigger the workflow.");

        return new
        {
            run = response.Data,
            message = response.Data?.ScheduledAt is { } scheduledAt
                ? $"Workflow run scheduled for {scheduledAt:O}. Use reschedule_workflow_run to move it or cancel_workflow_run to drop it."
                : "Workflow triggered. Use list_workflow_runs to follow its progress."
        };
    }

    /// <summary>
    /// Sends an event to the workflow steps that wait for it.
    /// </summary>
    [McpServerTool(Name = "send_workflow_event")]
    [Description("Sends an event to the WaitForEvent steps of the project that wait for it, which then continue their runs. This has real side effects - confirm with the user before calling it. Requires the workflow trigger permission.")]
    public async Task<object> SendWorkflowEventAsync(
        [Description("Name of the event.")] string eventName,
        [Description("Correlation of the event, for example an order id. Steps waiting for another correlation do not get it.")] string correlation = null,
        [Description("Payload; the steps return it as their result.")] JsonNode payload = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Trigger);

        var response = await _mediator.Send(new SendWorkflowEventCommand { EventName = eventName, Correlation = correlation, Payload = payload }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "Failed to send the event.");

        return new { received = response.Data };
    }

    /// <summary>
    /// Runs a finished workflow run again.
    /// </summary>
    [McpServerTool(Name = "rerun_workflow_run")]
    [Description("Runs a finished workflow run again with the same input, from the start or from a step (fromStepId) with the results of completed steps that do not depend on it kept. This has real side effects in production - confirm with the user before calling it. Requires the workflow trigger permission.")]
    public async Task<object> RerunWorkflowRunAsync(
        [Description("The finished run's GUID id.")] Guid workflowRunId,
        [Description("Id (GUID) of the step to start again from. Omit to run every step.")] Guid? fromStepId = null,
        [Description("true uses the workflow version of the run, false the published one. By default the run's version with fromStepId, the published one without.")] bool? useOriginalVersion = null,
        [Description("Why it is run again. Recorded against the run.")] string reason = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Trigger);

        var response = await _mediator.Send(new RerunWorkflowCommand
        {
            RunId = workflowRunId,
            FromStepId = fromStepId,
            UseOriginalVersion = useOriginalVersion,
            Reason = string.IsNullOrWhiteSpace(reason)
                ? $"Rerun of {workflowRunId} via MCP by {_guard.CallerName}"
                : $"{reason} (via MCP by {_guard.CallerName})"
        }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "Failed to run the workflow again.");

        return new { run = response.Data, message = "Workflow triggered. Use list_workflow_runs to follow its progress." };
    }

    /// <summary>
    /// Moves a workflow run that was triggered for later to another time.
    /// </summary>
    [McpServerTool(Name = "reschedule_workflow_run")]
    [Description("Moves a workflow run that was triggered for later (trigger_workflow with executeAt) to another time. Only a run that has not started yet can be moved. Requires the workflow trigger permission.")]
    public async Task<object> RescheduleWorkflowRunAsync(
        [Description("The run's GUID id.")] Guid workflowRunId,
        [Description("New UTC start time, ISO 8601. A time that has already passed starts the run right away.")] DateTime executeAt,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Trigger);

        var response = await _mediator.Send(new RescheduleWorkflowRunCommand
        {
            WorkflowRunId = workflowRunId,
            ExecuteAt = executeAt
        }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "Failed to reschedule the workflow run.");

        return new { workflowRunId, scheduledAt = response.Data, message = $"Workflow run rescheduled to {response.Data:O}." };
    }

    /// <summary>
    /// Gets a worker in full.
    /// </summary>
    /// <param name="workerId">Worker id to access details.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>Worker detail.</returns>
    /// <exception cref="McpException">Thrown when no worker exists with the given id.</exception>
    [McpServerTool(Name = "get_worker", ReadOnly = true)]
    [Description("Gets one worker in full: heartbeat, capacity and the job types it can execute. Use this to confirm a worker can actually run a given job type before creating or repointing a job at it.")]
    public async Task<object> GetWorkerAsync(
        [Description("The worker id, as returned by list_workers.")] string workerId,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkerManagement.Detail);

        var response = await _mediator.Send(new GetWorkerDetailQuery { WorkerId = workerId }, cancellationToken);

        if (response.Data == null)
            throw new McpException($"No worker found with id '{workerId}'.");

        return response.Data;
    }

    /// <summary>
    /// Deletes a worker registration.
    /// </summary>
    /// <remarks>
    /// Removes the registration only. A worker process that is still alive re-registers on its next heartbeat.
    /// </remarks>
    /// <param name="workerId">Worker id to delete.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>Id of the deleted worker.</returns>
    /// <exception cref="McpException">Thrown when the worker could not be deleted.</exception>
    [McpServerTool(Name = "delete_worker", Destructive = true)]
    [Description("Removes a worker registration from Fulow. This is for tidying up records of workers that no longer exist - it does not stop a running process, and a live worker simply re-registers on its next heartbeat. Jobs pointed at the deleted worker will stop being executed until a worker with that id appears again.")]
    public async Task<object> DeleteWorkerAsync(
        [Description("The worker id.")] string workerId,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkerManagement.Delete);

        var response = await _mediator.Send(new DeleteWorkerCommand { WorkerId = workerId }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "Failed to delete the worker.");

        return new { workerId = response.Data, message = "Worker registration removed." };
    }

    /// <summary>
    /// Gets a workflow in full, including its step graph.
    /// </summary>
    /// <param name="workflowId">Workflow id to access details.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>Workflow detail.</returns>
    /// <exception cref="McpException">Thrown when no workflow exists with the given id.</exception>
    [McpServerTool(Name = "get_workflow", ReadOnly = true)]
    [Description("Gets one workflow in full: its steps, edges, conditions, inputs and failure strategy. Use this to explain what a pipeline does or to work out which step is responsible for a failure.")]
    public async Task<object> GetWorkflowAsync(
        [Description("The workflow's GUID id, as returned by list_workflows.")] Guid workflowId,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Detail);

        var response = await _mediator.Send(new GetWorkflowDetailQuery { WorkflowId = workflowId }, cancellationToken);

        if (response.Data == null)
            throw new McpException($"No workflow found with id {workflowId}.");

        return response.Data;
    }

    /// <summary>
    /// Gets a workflow run flattened for reading, with each step carrying its own outcome and dependencies.
    /// </summary>
    /// <remarks>
    /// Deliberately uses <see cref="GetWorkflowRunAnalysisQuery"/> rather than the detail query the dashboard uses.
    /// The detail shape is a graph - separate step, edge and run collections keyed by GUID, plus canvas coordinates -
    /// which is right for drawing a DAG and wrong for answering a question about one.
    /// </remarks>
    /// <param name="runId">Workflow run id to access details.</param>
    /// <param name="maxOutputLength">Maximum characters of each step's output to return.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>Workflow run analysis.</returns>
    /// <exception cref="McpException">Thrown when no workflow run exists with the given id.</exception>
    [McpServerTool(Name = "get_workflow_run", ReadOnly = true)]
    [Description("Gets one workflow run with the outcome of each step, so you can see exactly where a pipeline stopped and which branch it took. Steps come back in execution order with their dependencies given as step names, so nothing has to be joined by id. failedSteps, skippedSteps and notReachedSteps give the shape of the collapse directly; a step with a null status never ran at all. Each step carries the id of the occurrence it produced - pass that to get_occurrence for the logs behind a failure.")]
    public async Task<object> GetWorkflowRunAsync(
        [Description("The run's GUID id, as returned by list_workflow_runs.")] Guid runId,
        [Description("Maximum characters of each step's output data to return. Pass 0 to omit outputs, or raise it when a data mapping is the thing being diagnosed.")] int maxOutputLength = 2000,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Detail);

        var response = await _mediator.Send(new GetWorkflowRunAnalysisQuery
        {
            RunId = runId,
            MaxOutputLength = Math.Clamp(maxOutputLength, 0, 20000)
        }, cancellationToken);

        if (response.Data == null)
            throw new McpException($"No workflow run found with id {runId}.");

        return response.Data;
    }

    /// <summary>
    /// Cancels a running workflow run.
    /// </summary>
    /// <param name="workflowRunId">Workflow run id to cancel.</param>
    /// <param name="reason">Cancellation reason, recorded against the run.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>Whether the run was cancelled.</returns>
    /// <exception cref="McpException">Thrown when the run could not be cancelled.</exception>
    [McpServerTool(Name = "cancel_workflow_run")]
    [Description("Cancels a workflow run that is still in progress. Steps already running are signalled to stop; steps not yet started are skipped.")]
    public async Task<object> CancelWorkflowRunAsync(
        [Description("The run's GUID id.")] Guid workflowRunId,
        [Description("Why it is being cancelled.")] string reason = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Update);  // same permission as the REST endpoint (MLV-API-07)

        var response = await _mediator.Send(new CancelWorkflowCommand
        {
            WorkflowRunId = workflowRunId,
            Reason = string.IsNullOrWhiteSpace(reason)
                ? $"Cancelled via MCP by {_guard.CallerName}"
                : $"{reason} (via MCP by {_guard.CallerName})"
        }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "Failed to cancel the workflow run.");

        return new { cancelled = response.Data, message = "Workflow run cancelled." };
    }

    /// <summary>
    /// Deletes a workflow along with its run history.
    /// </summary>
    /// <param name="workflowId">Workflow id to delete.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>Id of the deleted workflow.</returns>
    /// <exception cref="McpException">Thrown when the workflow could not be deleted.</exception>
    [McpServerTool(Name = "delete_workflow", Destructive = true)]
    [Description("Permanently deletes a workflow and its run history. This cannot be undone. If the intent is only to stop it running, call set_workflow_active with false instead. Confirm explicitly with the user before calling.")]
    public async Task<object> DeleteWorkflowAsync(
        [Description("The workflow's GUID id.")] Guid workflowId,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Delete);

        var response = await _mediator.Send(new DeleteWorkflowCommand { WorkflowId = workflowId }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "Failed to delete the workflow.");

        return new { workflowId = response.Data, message = "Workflow deleted." };
    }

    /// <summary>
    /// Creates a workflow with its step graph.
    /// </summary>
    /// <param name="name">Display name of the workflow.</param>
    /// <param name="steps">Steps making up the graph. Each needs a tempId that edges refer to.</param>
    /// <param name="edges">Directed connections between steps, referencing step tempIds.</param>
    /// <param name="description">Description of the workflow.</param>
    /// <param name="tags">Comma separated tags.</param>
    /// <param name="cronExpression">Six part cron expression for recurring execution, or null for manual only.</param>
    /// <param name="failureStrategy">What to do when a step fails.</param>
    /// <param name="maxStepRetries">Maximum retries per step.</param>
    /// <param name="maxRetryAfter">Maximum retry-after deferrals per step and run.</param>
    /// <param name="timeoutSeconds">Timeout for the whole workflow.</param>
    /// <param name="isActive">Whether the workflow is scheduled straight away.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>Id of the created workflow.</returns>
    /// <exception cref="McpException">Thrown when the workflow could not be created.</exception>
    [McpServerTool(Name = "create_workflow")]
    [Description("Creates a workflow: a graph of job steps with directed edges between them. Each step needs a tempId; edges connect steps by referencing those tempIds. Task steps need a jobId from list_jobs, or are inline: config { \"inline\": { \"workerId\": \"<worker>\", \"jobType\": \"<job type>\" } } (see list_workers) with the whole job data in input and no jobId - the workflow then owns a hidden job for the step, so prefer inline steps over creating a job per step. Transform nodes (nodeType Transform) run in the engine without a worker: config { \"expression\": \"<JSONata over input, run and steps.<key>.result>\" }, or { \"mode\": \"filter\", \"source\": \"<path of the list: steps.<key>.result when the result is the list itself, steps.<key>.result.<property> when a property holds it>\", \"match\": \"all|any\", \"conditions\": [ { \"field\": \"status\", \"operator\": \"eq|ne|gt|gte|lt|lte|contains|startsWith|exists|notExists\", \"value\": \"active\" } ] }, { \"mode\": \"map\", \"source\", \"fields\": [ { \"name\", \"path\" } ] } or { \"mode\": \"aggregate\", \"source\", \"groupBy\", \"aggregations\": [ { \"name\", \"function\": \"sum|count|avg|min|max|first|last|list|distinct\", \"field\" } ] }; their result is steps.<key>.result. The graph must be acyclic. Each step gets a key (lowercase slug) that expressions use. Condition nodes have config { \"expression\": \"{{ steps.<key>.result.x > 1 }}\" } and route through 'true' and 'false' source ports; Switch nodes have config { \"cases\": [ { \"port\": \"name\", \"expression\": \"{{ ... }}\" } ] } and the case ports plus 'default'; Delay nodes have config seconds or until; Merge nodes may have config mode all, any or count. The source port of Delay and Merge is 'out'. FileData nodes read or write CSV, Excel and JSON files in the engine, without a worker: config { \"operation\": \"read\", \"file\": \"{{ input.file }}\", \"format\": \"auto|csv|xlsx|json\" } gives the rows as steps.<key>.result.rows; { \"operation\": \"write\", \"rows\": \"{{ steps.<key>.result }}\", \"format\": \"csv|xlsx|json\", \"fileName\": \"report.xlsx\" } gives a file ref as steps.<key>.result.ref. Transform and FileData nodes have source ports 'success' and 'error'. A Task step has source ports 'success' (the default) and 'error'; an edge from 'error' handles its failure. A Task step's input is a JSON object merged over the job's data; its texts may hold {{ steps.<key>.result... }} expressions of steps before it. Build the graph carefully and show the user the intended flow before calling - a wrong edge produces a workflow that runs but does the wrong thing.")]
    public async Task<object> CreateWorkflowAsync(
        [Description("Display name of the workflow.")] string name,
        [Description("Steps in the graph. Each needs a unique tempId and should have a unique key; Task nodes need a jobId, or config.inline with workerId and jobType.")] List<CreateWorkflowStepDto> steps,
        [Description("Edges connecting steps by tempId. Use sourcePort 'true' or 'false' when the source is a condition node.")] List<CreateWorkflowEdgeDto> edges,
        [Description("Description of what the workflow does.")] string description = null,
        [Description("Comma separated tags.")] string tags = null,
        [Description("Six part cron expression (second minute hour day month dayOfWeek). Omit for manual only.")] string cronExpression = null,
        [Description("What to do when a step fails.")] WorkflowFailureStrategy failureStrategy = WorkflowFailureStrategy.StopOnFirstFailure,
        [Description("Maximum retries per step.")] int maxStepRetries = 0,
        [Description(MaxRetryAfterDescription + " Defaults to 10.")] int maxRetryAfter = 10,
        [Description("Timeout for the whole workflow in seconds.")] int? timeoutSeconds = null,
        [Description("Whether the workflow is scheduled straight away. Pass false to create it paused.")] bool isActive = true,
        [Description("IANA time zone of the cron expression, for example Europe/Istanbul. UTC when omitted.")] string timeZoneId = null,
        [Description("What happens to a run that is due while as many runs as allowed are active: Allow, Skip or Queue.")] WorkflowOverlapPolicy overlapPolicy = WorkflowOverlapPolicy.Allow,
        [Description("How many runs may be active at once, with Skip and Queue. One when omitted.")] int? maxConcurrentRuns = null,
        [Description("Raise an alert when a run has not finished this many seconds after it was due.")] int? deadlineSeconds = null,
        [Description("JSON Schema of the run input. Optional.")] JsonObject inputSchema = null,
        [Description("Input of the runs the cron schedule starts. Must match inputSchema.")] JsonNode scheduleInput = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Create);

        var response = await _mediator.Send(new CreateWorkflowCommand
        {
            Name = name,
            Description = description,
            Tags = tags,
            IsActive = isActive,
            FailureStrategy = failureStrategy,
            MaxStepRetries = maxStepRetries,
            MaxRetryAfter = maxRetryAfter,
            TimeoutSeconds = timeoutSeconds,
            CronExpression = cronExpression,
            TimeZoneId = timeZoneId,
            OverlapPolicy = overlapPolicy,
            MaxConcurrentRuns = maxConcurrentRuns,
            DeadlineSeconds = deadlineSeconds,
            InputSchema = inputSchema,
            ScheduleInput = scheduleInput,
            Steps = steps ?? [],
            Edges = edges ?? []
        }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "Failed to create the workflow.");

        return new
        {
            workflowId = response.Data,
            message = "Workflow created. Use get_workflow with this id to verify the graph."
        };
    }

    /// <summary>
    /// Checks a workflow draft with the rules a save applies. Saves nothing.
    /// </summary>
    /// <returns>Whether the draft is valid, and its problems.</returns>
    [McpServerTool(Name = "validate_workflow", ReadOnly = true)]
    [Description("Checks a workflow draft - steps and edges in the shape create_workflow takes - with the same rules a save applies, and returns its problems. Saves and changes nothing. Call it before create_workflow or update_workflow when a graph is large or has Condition, Switch, ForEach or TryCatch nodes, correct what it reports, and call it again until it is valid.")]
    public async Task<object> ValidateWorkflowAsync(
        [Description("Steps in the graph, as create_workflow takes them.")] List<CreateWorkflowStepDto> steps,
        [Description("Edges connecting steps by tempId, as create_workflow takes them.")] List<CreateWorkflowEdgeDto> edges = null,
        [Description("Display name; a placeholder is used when omitted.")] string name = null,
        [Description("JSON Schema of the run input. Optional.")] JsonObject inputSchema = null,
        [Description("Six part cron expression. Optional.")] string cronExpression = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Detail);

        var response = await _mediator.Send(new ValidateWorkflowDefinitionQuery
        {
            Workflow = new CreateWorkflowCommand
            {
                Name = string.IsNullOrWhiteSpace(name) ? "draft" : name,
                InputSchema = inputSchema,
                CronExpression = cronExpression,
                Steps = steps ?? [],
                Edges = edges ?? []
            }
        }, cancellationToken);

        var problems = response.Data ?? [];

        return new { valid = response.IsSuccess && problems.Count == 0, problems };
    }

    /// <summary>
    /// Pauses or resumes a workflow.
    /// </summary>
    /// <remarks>
    /// A metadata-only update, so unlike a definition change it is allowed while runs are in progress.
    /// </remarks>
    /// <param name="workflowId">Workflow id.</param>
    /// <param name="isActive">True to resume scheduling, false to pause it.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>Id of the updated workflow.</returns>
    /// <exception cref="McpException">Thrown when the workflow could not be updated.</exception>
    [McpServerTool(Name = "set_workflow_active", Idempotent = true)]
    [Description("Pauses or resumes a workflow without touching its definition. Works even while runs are in progress, so this is the right tool for stopping a misbehaving workflow from starting again. Running instances are unaffected - use cancel_workflow_run for those.")]
    public async Task<object> SetWorkflowActiveAsync(
        [Description("The workflow's GUID id.")] Guid workflowId,
        [Description("True to resume scheduling, false to pause.")] bool isActive,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Update);

        var response = await _mediator.Send(new UpdateWorkflowCommand
        {
            WorkflowId = workflowId,
            IsActive = new UpdateProperty<bool> { Value = isActive, IsUpdated = true }
        }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "Failed to update the workflow.");

        return new
        {
            workflowId = response.Data,
            isActive,
            message = isActive ? "Workflow resumed." : "Workflow paused. Runs already in progress are unaffected."
        };
    }

    /// <summary>
    /// Updates a workflow. Only the arguments that are supplied are changed.
    /// </summary>
    /// <remarks>
    /// Steps and edges are replaced as a unit: supply both or neither. Runs that are in progress keep
    /// the version they were started with.
    /// </remarks>
    /// <param name="workflowId">Workflow id to update.</param>
    /// <param name="name">New name, or null to leave unchanged.</param>
    /// <param name="description">New description, or null to leave unchanged.</param>
    /// <param name="tags">New comma separated tags, or null to leave unchanged.</param>
    /// <param name="cronExpression">New cron expression, or null to leave unchanged.</param>
    /// <param name="failureStrategy">New failure strategy, or null to leave unchanged.</param>
    /// <param name="maxStepRetries">New retry count, or null to leave unchanged.</param>
    /// <param name="maxRetryAfter">New retry-after deferral limit, or null to leave unchanged.</param>
    /// <param name="timeoutSeconds">New timeout, or null to leave unchanged.</param>
    /// <param name="steps">Replacement steps. Must be supplied together with <paramref name="edges"/>.</param>
    /// <param name="edges">Replacement edges. Must be supplied together with <paramref name="steps"/>.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>Id of the updated workflow.</returns>
    /// <exception cref="McpException">Thrown when the workflow could not be updated.</exception>
    [McpServerTool(Name = "update_workflow", Idempotent = true)]
    [Description("Updates a workflow. Only the arguments you supply are changed. To rewire the graph, supply both steps and edges - they replace the existing definition as a unit and take effect for new runs; active runs keep their version. Call get_workflow first so you are editing from the current definition rather than guessing it. To change one step, use update_workflow_step: it does not need the other steps. To pause a workflow use set_workflow_active instead.")]
    public async Task<object> UpdateWorkflowAsync(
        [Description("The workflow's GUID id.")] Guid workflowId,
        [Description("New display name. Omit to leave unchanged.")] string name = null,
        [Description("New description. Omit to leave unchanged.")] string description = null,
        [Description("New comma separated tags. Omit to leave unchanged.")] string tags = null,
        [Description("New six part cron expression. Omit to leave unchanged.")] string cronExpression = null,
        [Description("New failure strategy. Omit to leave unchanged.")] WorkflowFailureStrategy? failureStrategy = null,
        [Description("New maximum retries per step. Omit to leave unchanged.")] int? maxStepRetries = null,
        [Description(MaxRetryAfterDescription + " Omit to leave unchanged.")] int? maxRetryAfter = null,
        [Description("New workflow timeout in seconds. Omit to leave unchanged.")] int? timeoutSeconds = null,
        [Description("New IANA time zone of the cron expression. Omit to leave unchanged.")] string timeZoneId = null,
        [Description("New overlap policy. Omit to leave unchanged.")] WorkflowOverlapPolicy? overlapPolicy = null,
        [Description("New limit of active runs, with Skip and Queue. Omit to leave unchanged.")] int? maxConcurrentRuns = null,
        [Description("New deadline in seconds. Omit to leave unchanged.")] int? deadlineSeconds = null,
        [Description("New JSON Schema of the run input. Omit to leave unchanged.")] JsonObject inputSchema = null,
        [Description("New input of scheduled runs. Omit to leave unchanged.")] JsonNode scheduleInput = null,
        [Description("Replacement steps. Supply together with edges to rewire the graph. Send existing steps with their id as tempId and with their key.")] List<CreateWorkflowStepDto> steps = null,
        [Description("Replacement edges. Supply together with steps to rewire the graph.")] List<CreateWorkflowEdgeDto> edges = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Update);

        if (steps is null != edges is null)
            throw new McpException("Steps and edges must be supplied together. Send both to replace the graph, or neither to change only settings.");

        var command = new UpdateWorkflowCommand { WorkflowId = workflowId };

        if (name is not null)
            command.Name = new UpdateProperty<string> { Value = name, IsUpdated = true };

        if (description is not null)
            command.Description = new UpdateProperty<string> { Value = description, IsUpdated = true };

        if (tags is not null)
            command.Tags = new UpdateProperty<string> { Value = tags, IsUpdated = true };

        if (cronExpression is not null)
            command.CronExpression = new UpdateProperty<string> { Value = cronExpression, IsUpdated = true };

        if (failureStrategy is not null)
            command.FailureStrategy = new UpdateProperty<WorkflowFailureStrategy> { Value = failureStrategy.Value, IsUpdated = true };

        if (maxStepRetries is not null)
            command.MaxStepRetries = new UpdateProperty<int> { Value = maxStepRetries.Value, IsUpdated = true };

        if (maxRetryAfter is not null)
            command.MaxRetryAfter = new UpdateProperty<int> { Value = maxRetryAfter.Value, IsUpdated = true };

        if (timeoutSeconds is not null)
            command.TimeoutSeconds = new UpdateProperty<int?> { Value = timeoutSeconds, IsUpdated = true };

        if (timeZoneId is not null)
            command.TimeZoneId = new UpdateProperty<string> { Value = timeZoneId, IsUpdated = true };

        if (overlapPolicy is not null)
            command.OverlapPolicy = new UpdateProperty<WorkflowOverlapPolicy> { Value = overlapPolicy.Value, IsUpdated = true };

        if (maxConcurrentRuns is not null)
            command.MaxConcurrentRuns = new UpdateProperty<int?> { Value = maxConcurrentRuns, IsUpdated = true };

        if (deadlineSeconds is not null)
            command.DeadlineSeconds = new UpdateProperty<int?> { Value = deadlineSeconds, IsUpdated = true };

        if (inputSchema is not null)
            command.InputSchema = new UpdateProperty<JsonObject> { Value = inputSchema, IsUpdated = true };

        if (scheduleInput is not null)
            command.ScheduleInput = new UpdateProperty<JsonNode> { Value = scheduleInput, IsUpdated = true };

        if (steps is not null)
        {
            command.Steps = new UpdateProperty<List<CreateWorkflowStepDto>> { Value = steps, IsUpdated = true };
            command.Edges = new UpdateProperty<List<CreateWorkflowEdgeDto>> { Value = edges, IsUpdated = true };
        }

        var response = await _mediator.Send(command, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "Failed to update the workflow.");

        return new
        {
            workflowId = response.Data,
            message = "Workflow updated. Use get_workflow to confirm the result."
        };
    }

    /// <summary>
    /// Changes one step of a workflow. The other steps and the edges are taken from the stored definition, so the
    /// caller does not send them back, and the secret references in them never pass through it.
    /// </summary>
    /// <param name="workflowId">Workflow id.</param>
    /// <param name="stepKey">Key of the step to change.</param>
    /// <param name="stepName">New display name, or null to leave unchanged.</param>
    /// <param name="input">Merged into the step's input as a JSON merge patch, or null to leave unchanged.</param>
    /// <param name="config">Merged into the step's config as a JSON merge patch, or null to leave unchanged.</param>
    /// <param name="policy">Replacement retry policy, or null to leave unchanged.</param>
    /// <param name="delaySeconds">New delay before the step runs, or null to leave unchanged.</param>
    /// <param name="disabled">True to turn the step off, false to turn it on, or null to leave unchanged.</param>
    /// <param name="cancellationToken"></param>
    /// <returns>Id of the updated workflow.</returns>
    /// <exception cref="McpException">Thrown when the step could not be changed.</exception>
    [McpServerTool(Name = "update_workflow_step", Idempotent = true)]
    [Description("Changes one step of a workflow and publishes it, leaving every other step and edge exactly as stored. Prefer it to update_workflow whenever the graph itself does not change: you send only the step's key and what changes, never the other steps. input and config are merged as a JSON merge patch (RFC 7386): send only the properties to change; an object is merged into the one there, a property set to null is removed, anything else (strings, numbers, arrays) replaces the value. Read the step with get_workflow first so you know its key and the names of its input properties. New runs use the change; active runs keep their version.")]
    public async Task<object> UpdateWorkflowStepAsync(
        [Description("The workflow's GUID id.")] Guid workflowId,
        [Description("The key of the step to change, as get_workflow shows it, for example read_file.")] string stepKey,
        [Description("New display name of the step. Omit to leave unchanged.")] string stepName = null,
        [Description("Properties of the step's input (its job data) to set, merged into what is there. Omit to leave unchanged.")] JsonNode input = null,
        [Description("Properties of the step's config to set, merged into what is there. Omit to leave unchanged.")] JsonObject config = null,
        [Description("Replacement retry policy of the step. Omit to leave unchanged.")] WorkflowStepPolicy policy = null,
        [Description("New delay in seconds before the step runs. Omit to leave unchanged.")] int? delaySeconds = null,
        [Description("True to turn the step off (it is skipped), false to turn it back on. Omit to leave unchanged.")] bool? disabled = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Update);

        var detail = await _mediator.Send(new GetWorkflowDetailQuery { WorkflowId = workflowId }, cancellationToken);

        if (!detail.IsSuccess || detail.Data == null)
            throw new McpException(detail.Messages?.FirstOrDefault()?.Message ?? "The workflow was not found.");

        var steps = WorkflowStepPatch.ToSteps(detail.Data.Steps);
        var problem = WorkflowStepPatch.Apply(steps, stepKey, new WorkflowStepChange
        {
            StepName = stepName,
            Input = input,
            Config = config,
            Policy = policy,
            DelaySeconds = delaySeconds,
            Disabled = disabled,
        });

        if (problem != null)
            throw new McpException(problem);

        var response = await _mediator.Send(new UpdateWorkflowCommand
        {
            WorkflowId = workflowId,
            Steps = new UpdateProperty<List<CreateWorkflowStepDto>> { Value = steps, IsUpdated = true },
            Edges = new UpdateProperty<List<CreateWorkflowEdgeDto>> { Value = WorkflowStepPatch.ToEdges(detail.Data.Edges), IsUpdated = true },
        }, cancellationToken);

        if (!response.IsSuccess)
            throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "Failed to update the step.");

        return new
        {
            workflowId = response.Data,
            stepKey,
            message = detail.Data.Draft == null
                ? "Step updated and published. Use get_workflow to confirm the result."
                : "Step updated and published. The workflow also has an unpublished draft in the editor, which does not have this change; tell the user."
        };
    }
}
