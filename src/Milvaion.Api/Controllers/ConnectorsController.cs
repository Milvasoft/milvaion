using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Dtos.ConnectorDtos;
using Milvaion.Application.Features.Connectors;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Connector endpoints. A connection names the project secrets it sends; their values are never returned.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class ConnectorsController(IMediator mediator, IConnectorOAuthService oauthService) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// The connectors of the current project, with their actions.
    /// </summary>
    [Auth(PermissionCatalog.ConnectorManagement.List)]
    [HttpGet]
    public Task<Response<List<ConnectorDto>>> GetConnectorsAsync(CancellationToken cancellation) => _mediator.Send(new GetConnectorsQuery(), cancellation);

    /// <summary>
    /// What the caller may do on the connectors page.
    /// </summary>
    [Auth(PermissionCatalog.ConnectorManagement.List)]
    [HttpGet("settings")]
    public Task<Response<ConnectorSettingsDto>> GetConnectorSettingsAsync(CancellationToken cancellation) => _mediator.Send(new GetConnectorSettingsQuery(), cancellation);

    /// <summary>
    /// Imports an OpenAPI 3 document as a connector, or as a new version of one. Needs the SecretManagement.Update
    /// permission too. Returns the version.
    /// </summary>
    [Auth(PermissionCatalog.ConnectorManagement.Create)]
    [HttpPost("import")]
    [RequestSizeLimit(8 * 1024 * 1024)]
    public Task<Response<int>> ImportConnectorAsync(ImportConnectorCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes every version of an imported connector. Refused while a connection uses it.
    /// </summary>
    [Auth(PermissionCatalog.ConnectorManagement.Delete)]
    [HttpDelete("connector")]
    public Task<Response<string>> RemoveConnectorAsync([FromQuery] DeleteConnectorCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Lists the connections of the current project.
    /// </summary>
    [Auth(PermissionCatalog.ConnectorManagement.List)]
    [HttpPatch("connections")]
    public Task<ListResponse<ConnectorConnectionListDto>> GetConnectionsAsync(GetConnectorConnectionListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Creates a connection in the current project. Needs the SecretManagement.Update permission too.
    /// </summary>
    [Auth(PermissionCatalog.ConnectorManagement.Create)]
    [HttpPost("connection")]
    public Task<Response<Guid>> AddConnectionAsync(CreateConnectorConnectionCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Replaces the settings of a connection. Changing its address, authentication, settings or secrets needs the
    /// SecretManagement.Update permission too.
    /// </summary>
    [Auth(PermissionCatalog.ConnectorManagement.Update)]
    [HttpPut("connection")]
    public Task<Response<Guid>> UpdateConnectionAsync(UpdateConnectorConnectionCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Runs an action of a saved connection once through the HTTP worker and returns the occurrence. It sends the
    /// request. Needs the ScheduledJobManagement.Trigger permission too.
    /// </summary>
    [Auth(PermissionCatalog.ConnectorManagement.Update)]
    [HttpPost("connection/test")]
    public Task<Response<Guid>> TestActionAsync(TestConnectorActionCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Starts signing a connection in with OAuth 2 and returns the address of the provider's sign-in page. Needs the
    /// SecretManagement.Update permission too. The token is kept as a project secret the connection names.
    /// </summary>
    [Auth(PermissionCatalog.ConnectorManagement.Update)]
    [HttpPost("connection/oauth/start")]
    public Task<Response<string>> StartOAuthAsync(StartConnectorOAuthCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Where the OAuth provider sends the user back. The one-time state of the sign-in is the proof, so it needs no
    /// sign-in of its own. Redirects to the page the sign-in was started on.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("oauth/callback")]
    [ApiExplorerSettings(IgnoreApi = true)]
    public async Task<IActionResult> OAuthCallbackAsync([FromQuery] string state, [FromQuery] string code, [FromQuery] string error, CancellationToken cancellation)
    {
        var outcome = await oauthService.CompleteAsync(state, code, error, cancellation);

        if (outcome?.RedirectUrl != null)
            return Redirect(outcome.RedirectUrl);

        var text = outcome == null ? "This sign-in is finished or expired. Start it again from Milvaion."
                 : outcome.Connected ? $"The connection '{outcome.Message}' is signed in. You can close this page."
                 : $"The sign-in failed: {outcome.Message}";

        return Content(text, "text/plain");
    }

    /// <summary>
    /// Deletes a connection. The secrets it names stay.
    /// </summary>
    [Auth(PermissionCatalog.ConnectorManagement.Delete)]
    [HttpDelete("connection")]
    public Task<Response<Guid>> RemoveConnectionAsync([FromQuery] DeleteConnectorConnectionCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
