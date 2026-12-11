using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Audit;
using Milvaion.Application.Dtos.ActivityLogDtos;
using Milvaion.Application.Features.ActivityLogs;
using Milvaion.Application.Features.ActivityLogs.GetActivityLogList;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Activity Log endpoints.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class ActivityLogsController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Gets user activities.
    /// </summary>
    /// <param name="request"></param>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.ActivityLogManagement.List)]
    [HttpPatch]
    public Task<ListResponse<ActivityLogListDto>> GetActivityLogsAsync(GetActivityLogListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Checks the tamper-evident chain of the audit log, across every project. Reads every sealed row: run it on demand.
    /// </summary>
    /// <param name="cancellation"></param>
    /// <returns></returns>
    [Auth(PermissionCatalog.App.SuperAdmin)]
    [HttpGet("chain/verify")]
    public Task<Response<AuditChainReport>> VerifyAuditChainAsync(CancellationToken cancellation) => _mediator.Send(new VerifyAuditChainQuery(), cancellation);
}
