using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Dtos.AiDraftDtos;
using Milvaion.Application.Features.Ai.Drafting;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// AI drafts of workflows, fixes of failed steps, forms and app pages. A draft is returned for the user to review; nothing
/// is saved here.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class AiDraftsController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Shows what a draft would send, word for word. Sends nothing.
    /// </summary>
    [Auth(PermissionCatalog.AiAssistantManagement.Use)]
    [HttpPost("preview")]
    public Task<Response<AiDraftPreviewDto>> PreviewAsync(PreviewAiDraftQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Sends the previewed text to the picked connection and returns the draft with its problems. The provider may charge for it.
    /// </summary>
    [Auth(PermissionCatalog.AiAssistantManagement.Use)]
    [HttpPost]
    public Task<Response<AiDraftDto>> DraftAsync(DraftWithAiCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
