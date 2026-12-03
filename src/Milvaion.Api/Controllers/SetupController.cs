using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Milvaion.Api.AppStartup;
using Milvaion.Application.Features.Setup;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Endpoints of the first-run setup. Closed as soon as there is an administrator.
/// </summary>
[ApiController]
[AllowAnonymous]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
public class SetupController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Returns whether the setup is open.
    /// </summary>
    [HttpGet("status")]
    [EnableRateLimiting(StartupExtensions.LoginRateLimitPolicy)]
    public Task<Response<bool>> GetStatusAsync(CancellationToken cancellation) => _mediator.Send(new GetSetupStatusQuery(), cancellation);

    /// <summary>
    /// Creates the first administrator with the token from the console of the API.
    /// </summary>
    [HttpPost("complete")]
    [EnableRateLimiting(StartupExtensions.SetupRateLimitPolicy)]
    public Task<Response<bool>> CompleteAsync(CompleteSetupCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
