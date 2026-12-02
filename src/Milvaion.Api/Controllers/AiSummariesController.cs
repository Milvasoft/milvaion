using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Dtos.AiFailureAnalysisDtos;
using Milvaion.Application.Features.Ai.Summaries;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// AI summaries of logs and reports. Also needs the permission to see them.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class AiSummariesController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Shows what a summary would send, word for word. Sends nothing.
    /// </summary>
    [Auth(PermissionCatalog.AiAssistantManagement.Use)]
    [HttpGet("preview")]
    public Task<Response<AiSummaryPreviewDto>> PreviewAsync([FromQuery] PreviewSummaryQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Sends the previewed data to the picked connection. The provider may charge for it.
    /// </summary>
    [Auth(PermissionCatalog.AiAssistantManagement.Use)]
    [HttpPost]
    public Task<Response<AiFailureAnalysisDto>> SummarizeAsync(SummarizeCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
