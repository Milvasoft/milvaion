using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Dtos.AiConnectionDtos;
using Milvaion.Application.Features.Ai.Connections;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// AI connection endpoints. A connection names the project secret that holds its key; the key is never returned.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class AiConnectionsController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Lists the AI connections of the current project.
    /// </summary>
    [Auth(PermissionCatalog.AiConnectionManagement.List)]
    [HttpPatch]
    public Task<ListResponse<AiConnectionListDto>> GetAiConnectionsAsync(GetAiConnectionListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// What the caller may change on the connections page.
    /// </summary>
    [Auth(PermissionCatalog.AiConnectionManagement.List)]
    [HttpGet("settings")]
    public Task<Response<AiConnectionSettingsDto>> GetAiConnectionSettingsAsync(CancellationToken cancellation) => _mediator.Send(new GetAiConnectionSettingsQuery(), cancellation);

    /// <summary>
    /// Creates an AI connection in the current project. Needs the SecretManagement.Update permission too.
    /// </summary>
    [Auth(PermissionCatalog.AiConnectionManagement.Create)]
    [HttpPost("connection")]
    public Task<Response<Guid>> AddAiConnectionAsync(CreateAiConnectionCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Replaces the settings of an AI connection. The name cannot change. Changing the provider, base URL or
    /// secret needs the SecretManagement.Update permission too.
    /// </summary>
    [Auth(PermissionCatalog.AiConnectionManagement.Update)]
    [HttpPut("connection")]
    public Task<Response<Guid>> UpdateAiConnectionAsync(UpdateAiConnectionCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes an AI connection. The secret that holds its key stays.
    /// </summary>
    [Auth(PermissionCatalog.AiConnectionManagement.Delete)]
    [HttpDelete("connection")]
    public Task<Response<Guid>> RemoveAiConnectionAsync([FromQuery] DeleteAiConnectionCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Sends one short prompt through a saved connection. The provider may charge for it.
    /// </summary>
    [Auth(PermissionCatalog.AiConnectionManagement.Update)]
    [HttpPost("connection/test")]
    public Task<Response<AiConnectionTestResultDto>> TestAiConnectionAsync(TestAiConnectionCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
