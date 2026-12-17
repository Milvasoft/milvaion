using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Fulow.Application.Dtos.AiUsageDtos;
using Fulow.Application.Features.Ai.Usage;
using Fulow.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Fulow.Api.Controllers;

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
