using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Dtos.AiUsageDtos;
using Milvaion.Application.Features.Ai.Usage;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// AI usage endpoints.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class AiUsageController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// AI usage of the current project, added up by connection, workflow and workflow run.
    /// </summary>
    [Auth(PermissionCatalog.AiBudgetManagement.List)]
    [HttpGet("summary")]
    public Task<Response<AiUsageSummaryDto>> GetAiUsageSummaryAsync([FromQuery] GetAiUsageSummaryQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
