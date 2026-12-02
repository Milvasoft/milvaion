using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Dtos.AiBudgetDtos;
using Milvaion.Application.Features.Ai.Budgets;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// AI budget endpoints.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class AiBudgetsController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Lists the AI budgets of the current project with what is used of them.
    /// </summary>
    [Auth(PermissionCatalog.AiBudgetManagement.List)]
    [HttpGet]
    public Task<Response<List<AiBudgetDto>>> GetAiBudgetsAsync(CancellationToken cancellation) => _mediator.Send(new GetAiBudgetListQuery(), cancellation);

    /// <summary>
    /// Creates an AI budget in the current project.
    /// </summary>
    [Auth(PermissionCatalog.AiBudgetManagement.Create)]
    [HttpPost("budget")]
    public Task<Response<Guid>> AddAiBudgetAsync(CreateAiBudgetCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Replaces the settings of an AI budget.
    /// </summary>
    [Auth(PermissionCatalog.AiBudgetManagement.Update)]
    [HttpPut("budget")]
    public Task<Response<Guid>> UpdateAiBudgetAsync(UpdateAiBudgetCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes an AI budget. Recorded usage stays.
    /// </summary>
    [Auth(PermissionCatalog.AiBudgetManagement.Delete)]
    [HttpDelete("budget")]
    public Task<Response<Guid>> RemoveAiBudgetAsync([FromQuery] DeleteAiBudgetCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
