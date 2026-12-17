using Fulow.Application.Dtos.ActivityLogDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.Request;

namespace Fulow.Application.Features.ActivityLogs.GetActivityLogList;

/// <summary>
/// Data transfer object for user activity log list.
/// </summary>
public record GetActivityLogListQuery : ListRequest, IListRequestQuery<ActivityLogListDto>
{
}
