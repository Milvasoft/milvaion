using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Execution;
using Milvaion.Application.Features.Durable;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Durable execution: what the durable code of an occurrence recorded (StepAsync, SleepAsync, WaitForEventAsync).
/// </summary>
/// <remarks>
/// Events for waiting jobs go through <c>POST workflows/events</c>; a suspended occurrence is cancelled with
/// <c>POST jobs/occurrences/cancel</c>.
/// </remarks>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class DurableController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// The checkpoints of an occurrence and what it waits for. Null data when its code made no durable call.
    /// </summary>
    [Auth(PermissionCatalog.ScheduledJobManagement.Detail)]
    [HttpGet("timeline")]
    public Task<Response<DurableTimelineDto>> GetTimelineAsync([FromQuery] GetDurableTimelineQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
