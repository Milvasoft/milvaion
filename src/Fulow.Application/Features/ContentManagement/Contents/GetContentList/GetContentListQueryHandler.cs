using Fulow.Application.Dtos.ContentManagementDtos.ContentDtos;
using Fulow.Domain.ContentManagement;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Fulow.Application.Features.ContentManagement.Contents.GetContentList;

/// <summary>
/// Handles the content list operation.
/// </summary>
/// <param name="resourceGroupRepository"></param>
public class GetContentListQueryHandler(IFulowRepositoryBase<Content> resourceGroupRepository) : IInterceptable, IListQueryHandler<GetContentListQuery, ContentListDto>
{
    private readonly IFulowRepositoryBase<Content> _resourceGroupRepository = resourceGroupRepository;

    /// <inheritdoc/>
    public async Task<ListResponse<ContentListDto>> Handle(GetContentListQuery request, CancellationToken cancellationToken)
    {
        var response = await _resourceGroupRepository.GetAllAsync(request, projection: ContentListDto.Projection, cancellationToken: cancellationToken);

        return response;
    }
}
