using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Milvaion.Api.AppStartup;
using Milvaion.Api.Utils;
using Milvaion.Application.Features.ApprovalLinks;
using Milvaion.Application.Interfaces.Approvals;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Endpoints of the page of approval links. Answering needs a signed-in user with one of the approver roles, unless the
/// approval lets whoever holds the link answer. There is no GET on purpose: link previews and mail scanners fetch addresses.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[EnableRateLimiting(StartupExtensions.LoginRateLimitPolicy)]
public class ApprovalLinksController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Returns what a visitor who is not signed in may see. Changes nothing.
    /// </summary>
    [AllowAnonymous]
    [HttpPost("view")]
    public Task<Response<ApprovalLinkView>> ViewAsync(ViewApprovalLinkCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Returns what the signed-in user may see. Changes nothing.
    /// </summary>
    [Auth]
    [InteractiveOnly]
    [HttpPost("open")]
    public Task<Response<ApprovalLinkView>> OpenAsync(OpenApprovalLinkCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Answers as the signed-in user and uses up the link.
    /// </summary>
    [Auth]
    [InteractiveOnly]
    [HttpPost("respond")]
    public Task<Response<bool>> RespondAsync(RespondToApprovalLinkCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Answers without a sign-in and uses up the link. Refused unless the approval allows it.
    /// </summary>
    [AllowAnonymous]
    [HttpPost("respond/link")]
    public Task<Response<bool>> RespondAsLinkAsync(RespondAsApprovalLinkCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
