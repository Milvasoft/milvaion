using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Features.ExecutionLimits;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Rate limits and concurrency groups of the current project.
/// </summary>
/// <remarks>
/// A rate limit allows a number of units in a fixed window (second, minute, hour or day); jobs and workflow steps name
/// the limits they spend from, and worker code spends units with <c>POST limits/rate/consume</c>. A per-key limit counts
/// each key value apart. A concurrency group caps the active runs of every job and workflow that names it.
/// </remarks>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class LimitsController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// The rate limits and concurrency groups of the project.
    /// </summary>
    [Auth(PermissionCatalog.ExecutionLimitManagement.List)]
    [HttpGet]
    public Task<Response<ExecutionLimitsDto>> GetLimitsAsync(CancellationToken cancellation) => _mediator.Send(new GetExecutionLimitsQuery(), cancellation);

    /// <summary>
    /// Units spent in the current windows, and active and waiting runs of each concurrency group.
    /// </summary>
    [Auth(PermissionCatalog.ExecutionLimitManagement.List)]
    [HttpGet("usage")]
    public Task<Response<ExecutionLimitUsageDto>> GetUsageAsync([FromQuery] GetExecutionLimitUsageQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Creates a rate limit, or changes the one whose id is given.
    /// </summary>
    [Auth(PermissionCatalog.ExecutionLimitManagement.Update)]
    [HttpPut("rate")]
    public Task<Response<Guid>> SaveRateLimitAsync(SaveRateLimitCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes a rate limit.
    /// </summary>
    [Auth(PermissionCatalog.ExecutionLimitManagement.Delete)]
    [HttpDelete("rate")]
    public Task<Response<Guid>> DeleteRateLimitAsync([FromQuery] DeleteRateLimitCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Spends units of a rate limit for worker code. The answer says whether they were spent and, if not, how long to wait.
    /// </summary>
    [Auth(PermissionCatalog.ExecutionLimitManagement.Consume)]
    [HttpPost("rate/consume")]
    public Task<Response<RateLimitConsumeDto>> ConsumeRateLimitAsync(ConsumeRateLimitCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Creates a concurrency group, or changes the one whose id is given.
    /// </summary>
    [Auth(PermissionCatalog.ExecutionLimitManagement.Update)]
    [HttpPut("concurrency")]
    public Task<Response<Guid>> SaveConcurrencyLimitAsync(SaveConcurrencyLimitCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes a concurrency group.
    /// </summary>
    [Auth(PermissionCatalog.ExecutionLimitManagement.Delete)]
    [HttpDelete("concurrency")]
    public Task<Response<Guid>> DeleteConcurrencyLimitAsync([FromQuery] DeleteConcurrencyLimitCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
