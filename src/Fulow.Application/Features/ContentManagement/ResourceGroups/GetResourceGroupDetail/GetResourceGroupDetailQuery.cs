using Fulow.Application.Dtos.ContentManagementDtos.ResourceGroupDtos;
using Milvasoft.Components.CQRS.Query;

namespace Fulow.Application.Features.ContentManagement.ResourceGroups.GetResourceGroupDetail;

/// <summary>
/// Data transfer object for resource group details.
/// </summary>
public record GetResourceGroupDetailQuery : IQuery<ResourceGroupDetailDto>
{
    /// <summary>
    /// Resource group id to access details.
    /// </summary>
    public int ResourceGroupId { get; set; }
}
