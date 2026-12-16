using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Dtos.WorkflowDtos;
using Milvaion.Application.Features.Workflows.CancelWorkflow;
using Milvaion.Application.Features.Workflows.RescheduleWorkflowRun;
using Milvaion.Application.Features.Workflows.CreateWorkflow;
using Milvaion.Application.Features.Workflows.DeleteWorkflow;
using Milvaion.Application.Features.Workflows.GetWorkflowDetail;
using Milvaion.Application.Features.Workflows.GetWorkflowDiff;
using Milvaion.Application.Features.Workflows.GetWorkflowList;
using Milvaion.Application.Features.Workflows.GetWorkflowRunDetail;
using Milvaion.Application.Features.Workflows.GetWorkflowRunList;
using Milvaion.Application.Features.Workflows.InlineTasks;
using Milvaion.Application.Features.Workflows.PreviewExpression;
using Milvaion.Application.Features.Workflows.PreviewTransform;
using Milvaion.Application.Features.Workflows.PublishWorkflow;
using Milvaion.Application.Features.Workflows.RerunWorkflow;
using Milvaion.Application.Features.Workflows.RestoreWorkflow;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Features.Workflows.TestWorkflow;
using Milvaion.Application.Features.Workflows.UpdateWorkflow;
using Milvaion.Application.Features.Workflows.ValidateWorkflow;
using Milvaion.Application.Features.Workflows.Approvals;
using Milvaion.Application.Features.Workflows.WorkflowEvents;
using Milvaion.Application.Features.Workflows.WorkflowTriggers;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Workflow (Job Chaining / DAG) endpoints.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class WorkflowsController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Gets workflows.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.List)]
    [HttpPatch]
    public Task<ListResponse<WorkflowListDto>> GetWorkflowsAsync(GetWorkflowListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Gets workflow detail with steps.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Detail)]
    [HttpGet("workflow")]
    public Task<Response<WorkflowDetailDto>> GetWorkflowAsync([FromQuery] GetWorkflowDetailQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Creates a new workflow with steps (DAG definition).
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Create)]
    [HttpPost("workflow")]
    public Task<Response<Guid>> CreateWorkflowAsync(CreateWorkflowCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Updates an existing workflow's settings.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Update)]
    [HttpPut("workflow")]
    public Task<Response<Guid>> UpdateWorkflowAsync(UpdateWorkflowCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes a workflow.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Delete)]
    [HttpDelete("workflow")]
    public Task<Response<Guid>> DeleteWorkflowAsync([FromQuery] DeleteWorkflowCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Makes the draft the version new runs use. Runs that are active keep theirs.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Update)]
    [HttpPost("workflow/publish")]
    public Task<Response<int>> PublishWorkflowAsync(PublishWorkflowCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Copies the definition of an earlier version into the draft.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Update)]
    [HttpPost("workflow/restore")]
    public Task<Response<bool>> RestoreWorkflowAsync(RestoreWorkflowCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Throws the draft away.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Update)]
    [HttpDelete("workflow/draft")]
    public Task<Response<bool>> DiscardWorkflowDraftAsync([FromQuery] DiscardWorkflowDraftCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Compares two versions of a workflow, by default the published one with the draft.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Detail)]
    [HttpGet("workflow/diff")]
    public Task<Response<WorkflowDiffDto>> GetWorkflowDiffAsync([FromQuery] GetWorkflowDiffQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Checks a workflow with the rules a save applies and returns its problems. Saves nothing.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Detail)]
    [HttpPost("workflow/validate")]
    public Task<Response<List<string>>> ValidateWorkflowAsync(ValidateWorkflowDefinitionQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Triggers a workflow run (creates a WorkflowRun and dispatches root steps).
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Trigger)]
    [HttpPost("workflow/trigger")]
    public Task<Response<TriggerWorkflowResponse>> TriggerWorkflowAsync(TriggerWorkflowCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Runs the draft of a workflow, or one step of it, as a test: published runs, schedules and triggers are not affected.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Trigger)]
    [HttpPost("workflow/test")]
    public Task<Response<TriggerWorkflowResponse>> TestWorkflowAsync(TestWorkflowCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Cancels a running workflow (cancels running steps, skips pending steps).
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Update)]
    [HttpPost("workflow/cancel")]
    public Task<Response<bool>> CancelWorkflowAsync(CancelWorkflowCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Moves a run that was triggered for later (executeAt) to another time. Only runs that have not started can be moved.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Trigger)]
    [HttpPut("workflow/run/schedule")]
    public Task<Response<DateTime>> RescheduleWorkflowRunAsync(RescheduleWorkflowRunCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Runs a finished run again with the same input, from the start or from a step.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Trigger)]
    [HttpPost("runs/rerun")]
    public Task<Response<TriggerWorkflowResponse>> RerunWorkflowAsync(RerunWorkflowCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Gets workflow runs with optional workflow filter.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.List)]
    [HttpPatch("runs")]
    public Task<ListResponse<WorkflowRunListDto>> GetWorkflowRunsAsync(GetWorkflowRunListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Gets workflow run detail with step run states (for DAG visualization).
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Detail)]
    [HttpGet("runs/run")]
    public Task<Response<WorkflowRunDetailDto>> GetWorkflowRunDetailAsync([FromQuery] GetWorkflowRunDetailQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Evaluates an expression template against sample data.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Detail)]
    [HttpPost("expressions/preview")]
    public Task<Response<ExpressionPreviewDto>> PreviewExpressionAsync(PreviewExpressionQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Runs the configuration of a Transform node against sample data, with the engine's limits.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Detail)]
    [HttpPost("transforms/preview")]
    public Task<Response<TransformPreviewDto>> PreviewTransformAsync(PreviewTransformQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Makes the job behind an inline step a job of its own, which the step then refers to. Returns the job's id.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Update)]
    [Auth(PermissionCatalog.ScheduledJobManagement.Create)]
    [HttpPost("workflow/steps/promote")]
    public Task<Response<Guid>> PromoteWorkflowStepAsync(PromoteWorkflowStepCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Sends an event to the WaitForEvent steps of the project that wait for it. Returns how many got it.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Trigger)]
    [HttpPost("events")]
    public Task<Response<int>> SendWorkflowEventAsync(SendWorkflowEventCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// The approvals of the project that wait for the caller: those it holds an approver role of.
    /// </summary>
    [Auth]
    [HttpPatch("approvals")]
    public Task<Response<List<WorkflowApprovalDto>>> GetWorkflowApprovalsAsync(GetWorkflowApprovalsQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Approves or rejects as the signed-in user, who must hold one of the approval's approver roles.
    /// </summary>
    [Auth]
    [HttpPost("approvals/respond")]
    public Task<Response<bool>> RespondToWorkflowApprovalAsync(RespondToWorkflowApprovalCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// The MCP servers Agent steps may call (MilvaionConfig:Agents:AllowedMcpServers): their addresses only.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Update)]
    [HttpGet("agents/mcp-servers")]
    public Task<Response<List<string>>> GetAllowedMcpServersAsync(CancellationToken cancellation) => _mediator.Send(new Milvaion.Application.Features.Workflows.Agents.GetAllowedMcpServersQuery(), cancellation);

    /// <summary>
    /// Lets a tool call of an Agent node that waits for an approval run, or refuses it.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Trigger)]
    [HttpPost("agents/decisions")]
    public Task<Response<bool>> DecideAgentCallAsync(Milvaion.Application.Features.Workflows.Agents.DecideAgentCallCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Lists the triggers of a workflow, with the settings and state of event triggers.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Detail)]
    [HttpGet("workflow/triggers")]
    public Task<Response<List<WorkflowTriggerDto>>> GetWorkflowTriggersAsync([FromQuery] GetWorkflowTriggersQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Creates a trigger: a webhook (its token is returned only here), or an event trigger of another kind with its
    /// settings. Requires the update and the trigger permission.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Update)]
    [Auth(PermissionCatalog.WorkflowManagement.Trigger)]
    [HttpPost("workflow/triggers")]
    public Task<Response<WorkflowTriggerTokenDto>> AddWorkflowTriggerAsync(CreateWorkflowTriggerCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Changes a trigger: its name, whether it is on, its limits, the settings of an event trigger, or forgets what an
    /// event trigger has seen. Requires the update and the trigger permission.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Update)]
    [Auth(PermissionCatalog.WorkflowManagement.Trigger)]
    [HttpPut("workflow/triggers")]
    public Task<Response<bool>> UpdateWorkflowTriggerAsync(UpdateWorkflowTriggerCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Gives a webhook trigger a new token. The old one stops working. Requires the update and the trigger permission.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Update)]
    [Auth(PermissionCatalog.WorkflowManagement.Trigger)]
    [HttpPost("workflow/triggers/rotate")]
    public Task<Response<WorkflowTriggerTokenDto>> RotateWorkflowTriggerTokenAsync(RotateWorkflowTriggerTokenCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes a trigger.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Update)]
    [HttpDelete("workflow/triggers")]
    public Task<Response<bool>> RemoveWorkflowTriggerAsync([FromQuery] DeleteWorkflowTriggerCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Tries the settings of an event trigger once, saved or not: reads a few events and evaluates the condition on them.
    /// Starts no run and changes nothing at the source. Requires the update and the trigger permission, since it reaches
    /// the source with the trigger's secrets.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Update)]
    [Auth(PermissionCatalog.WorkflowManagement.Trigger)]
    [HttpPost("workflow/triggers/test")]
    public Task<Response<WorkflowTriggerTestDto>> TestWorkflowTriggerAsync(TestWorkflowTriggerCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
