using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Api.Utils;
using Milvaion.Application.Features.AuditForwarders;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// SIEM forwarders of the audit log: Syslog (CEF, LEEF, JSON), HTTP (JSON, Splunk HEC) and OTLP.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
[InteractiveOnly]
public class AuditForwardersController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Lists the forwarders and how far each has delivered. Secrets are never returned.
    /// </summary>
    [Auth(PermissionCatalog.AuditForwarderManagement.List)]
    [HttpGet]
    public Task<Response<AuditForwarderListDto>> GetAuditForwardersAsync(CancellationToken cancellation) => _mediator.Send(new GetAuditForwarderListQuery(), cancellation);

    /// <summary>
    /// Adds a forwarder.
    /// </summary>
    [Auth(PermissionCatalog.AuditForwarderManagement.Create)]
    [HttpPost("forwarder")]
    public Task<Response<Guid>> AddAuditForwarderAsync(CreateAuditForwarderCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Changes a forwarder.
    /// </summary>
    [Auth(PermissionCatalog.AuditForwarderManagement.Update)]
    [HttpPut("forwarder")]
    public Task<Response<Guid>> UpdateAuditForwarderAsync(UpdateAuditForwarderCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Sends one test event through a saved forwarder or with unsaved settings.
    /// </summary>
    [Auth(PermissionCatalog.AuditForwarderManagement.Update, PermissionCatalog.AuditForwarderManagement.Create)]
    [HttpPost("forwarder/test")]
    public Task<Response<AuditForwarderTestResultDto>> TestAuditForwarderAsync(TestAuditForwarderCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes a forwarder.
    /// </summary>
    [Auth(PermissionCatalog.AuditForwarderManagement.Delete)]
    [HttpDelete("forwarder")]
    public Task<Response<Guid>> RemoveAuditForwarderAsync([FromQuery] DeleteAuditForwarderCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
