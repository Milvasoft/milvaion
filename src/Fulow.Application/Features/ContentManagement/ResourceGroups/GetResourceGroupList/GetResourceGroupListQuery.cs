using Fulow.Application.Dtos.ContentManagementDtos.ResourceGroupDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.Request;

namespace Fulow.Application.Features.ContentManagement.ResourceGroups.GetResourceGroupList;

/// <summary>
/// Data transfer object for resource group list.
/// </summary>
public record GetResourceGroupListQuery : ListRequest, IListRequestQuery<ResourceGroupListDto>
{
}