using Fulow.Application.Dtos.ContentManagementDtos.ResourceGroupDtos;
using Fulow.Domain.ContentManagement;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Fulow.Application.Features.ContentManagement.ResourceGroups.GetResourceGroupList;

/// <summary>
/// Handles the resource group list operation.
/// </summary>
/// <param name="resourceGroupRepository"></param>
public class GetResourceGroupListQueryHandler(IFulowRepositoryBase<ResourceGroup> resourceGroupRepository) : IInterceptable, IListQueryHandler<GetResourceGroupListQuery, ResourceGroupListDto>
{
    private readonly IFulowRepositoryBase<ResourceGroup> _resourceGroupRepository = resourceGroupRepository;

    /// <inheritdoc/>
    public async Task<ListResponse<ResourceGroupListDto>> Handle(GetResourceGroupListQuery request, CancellationToken cancellationToken)
    {
        var response = await _resourceGroupRepository.GetAllAsync(request, projection: ResourceGroupListDto.Projection, cancellationToken: cancellationToken);

        return response;
    }
}
