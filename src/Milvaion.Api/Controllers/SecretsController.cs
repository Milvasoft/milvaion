using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Dtos.SecretDtos;
using Milvaion.Application.Features.Secrets;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Database secret endpoints. Job data of the same project references a secret with <c>{{secret:name}}</c>;
/// the value is stored encrypted and never returned.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class SecretsController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Lists the secrets of the current project, without values.
    /// </summary>
    [Auth(PermissionCatalog.SecretManagement.List)]
    [HttpPatch]
    public Task<ListResponse<SecretListDto>> GetSecretsAsync(GetSecretListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Whether database secrets are enabled (an encryption key is configured) and the provider order.
    /// </summary>
    [Auth(PermissionCatalog.SecretManagement.List)]
    [HttpGet("settings")]
    public Task<Response<SecretSettingsDto>> GetSecretSettingsAsync(CancellationToken cancellation) => _mediator.Send(new GetSecretSettingsQuery(), cancellation);

    /// <summary>
    /// Creates a secret in the current project.
    /// </summary>
    [Auth(PermissionCatalog.SecretManagement.Create)]
    [HttpPost("secret")]
    public Task<Response<Guid>> AddSecretAsync(CreateSecretCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Changes the description and, when a value is sent, the value of a secret.
    /// </summary>
    [Auth(PermissionCatalog.SecretManagement.Update)]
    [HttpPut("secret")]
    public Task<Response<Guid>> UpdateSecretAsync(UpdateSecretCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes a secret. Jobs that still reference it fail at dispatch.
    /// </summary>
    [Auth(PermissionCatalog.SecretManagement.Delete)]
    [HttpDelete("secret")]
    public Task<Response<Guid>> RemoveSecretAsync([FromQuery] DeleteSecretCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
