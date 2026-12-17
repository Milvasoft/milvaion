using Fulow.Application.Dtos.UserDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.Request;

namespace Fulow.Application.Features.Users.GetUserList;

/// <summary>
/// Data transfer object for user list.
/// </summary>
public record GetUserListQuery : ListRequest, IListRequestQuery<UserListDto>
{
}