using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Milvaion.Api.AppStartup;
using Milvaion.Application.Features.ApprovalLinks;
using Milvaion.Application.Interfaces.Approvals;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Endpoints of the confirmation page of approval links. The signed token takes the place of a sign-in. There is no GET on
/// purpose: link previews and mail scanners fetch addresses.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[AllowAnonymous]
[EnableRateLimiting(StartupExtensions.LoginRateLimitPolicy)]
public class ApprovalLinksController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Returns what the link is about. Changes nothing.
    /// </summary>
    [HttpPost("view")]
    public Task<Response<ApprovalLinkView>> ViewAsync(ViewApprovalLinkCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Answers the approval and uses up the link.
    /// </summary>
    [HttpPost("respond")]
    public Task<Response<bool>> RespondAsync(RespondToApprovalLinkCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
