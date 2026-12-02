using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Dtos.AiFailureAnalysisDtos;
using Milvaion.Application.Features.Ai.FailureAnalysis;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// AI analysis of failed executions. Also needs the permission to see executions.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class AiFailureAnalysisController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Shows what an analysis would send, word for word. Sends nothing.
    /// </summary>
    [Auth(PermissionCatalog.AiAssistantManagement.Use)]
    [HttpGet("preview")]
    public Task<Response<AiFailureAnalysisPreviewDto>> PreviewAsync([FromQuery] PreviewFailureAnalysisQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Sends the previewed data to the picked connection. The provider may charge for it.
    /// </summary>
    [Auth(PermissionCatalog.AiAssistantManagement.Use)]
    [HttpPost]
    public Task<Response<AiFailureAnalysisDto>> AnalyzeAsync(AnalyzeFailureCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
