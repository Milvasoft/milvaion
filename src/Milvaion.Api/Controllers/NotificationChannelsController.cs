using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Api.Utils;
using Milvaion.Application.Dtos.NotificationChannelDtos;
using Milvaion.Application.Features.NotificationChannels;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Notification channels added in the panel. Secrets, including webhook addresses, are write-only. Api keys are refused.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
[InteractiveOnly]
public class NotificationChannelsController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Lists the channels, without secrets.
    /// </summary>
    [Auth(PermissionCatalog.NotificationChannelManagement.List)]
    [HttpGet]
    public Task<Response<NotificationChannelListDto>> GetNotificationChannelsAsync(CancellationToken cancellation) => _mediator.Send(new GetNotificationChannelListQuery(), cancellation);

    /// <summary>
    /// Creates a channel.
    /// </summary>
    [Auth(PermissionCatalog.NotificationChannelManagement.Create)]
    [HttpPost("channel")]
    public Task<Response<Guid>> AddNotificationChannelAsync(CreateNotificationChannelCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Replaces the settings of a channel. An empty secret keeps the stored one.
    /// </summary>
    [Auth(PermissionCatalog.NotificationChannelManagement.Update)]
    [HttpPut("channel")]
    public Task<Response<Guid>> UpdateNotificationChannelAsync(UpdateNotificationChannelCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Sends a test message through a saved channel. Returns a fixed outcome, never what the other side answered.
    /// </summary>
    [Auth(PermissionCatalog.NotificationChannelManagement.Update)]
    [HttpPost("channel/test")]
    public Task<Response<NotificationChannelTestResultDto>> TestNotificationChannelAsync(TestNotificationChannelCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes a channel.
    /// </summary>
    [Auth(PermissionCatalog.NotificationChannelManagement.Delete)]
    [HttpDelete("channel")]
    public Task<Response<Guid>> RemoveNotificationChannelAsync([FromQuery] DeleteNotificationChannelCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
