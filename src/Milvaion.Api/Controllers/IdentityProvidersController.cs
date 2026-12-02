using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Api.Utils;
using Milvaion.Application.Dtos.IdentityProviderDtos;
using Milvaion.Application.Features.IdentityProviders;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Identity provider (SSO) endpoints. A provider decides who can sign in and with which roles, so only a super admin may
/// change one, and never with an api key. Secrets are write-only.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
[InteractiveOnly]
public class IdentityProvidersController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Lists the providers, without secrets. Those from the configuration files are read-only.
    /// </summary>
    [Auth(PermissionCatalog.IdentityProviderManagement.List)]
    [HttpGet]
    public Task<Response<IdentityProviderListDto>> GetIdentityProvidersAsync(CancellationToken cancellation) => _mediator.Send(new GetIdentityProviderListQuery(), cancellation);

    /// <summary>
    /// Creates a provider.
    /// </summary>
    [Auth(PermissionCatalog.App.SuperAdmin)]
    [HttpPost("provider")]
    public Task<Response<Guid>> AddIdentityProviderAsync(CreateIdentityProviderCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Replaces the settings of a provider. An empty secret keeps the stored one.
    /// </summary>
    [Auth(PermissionCatalog.App.SuperAdmin)]
    [HttpPut("provider")]
    public Task<Response<Guid>> UpdateIdentityProviderAsync(UpdateIdentityProviderCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Tests a saved provider. Returns a fixed outcome, never what the provider answered.
    /// </summary>
    [Auth(PermissionCatalog.App.SuperAdmin)]
    [HttpPost("provider/test")]
    public Task<Response<IdentityProviderTestResultDto>> TestIdentityProviderAsync(TestIdentityProviderCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes a provider.
    /// </summary>
    [Auth(PermissionCatalog.App.SuperAdmin)]
    [HttpDelete("provider")]
    public Task<Response<Guid>> RemoveIdentityProviderAsync([FromQuery] DeleteIdentityProviderCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
