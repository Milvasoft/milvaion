using Fulow.Application.Dtos.ContentManagementDtos.NamespaceDtos;
using Fulow.Domain.ContentManagement;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.Enums;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Fulow.Application.Features.ContentManagement.Namespaces.GetNamespaceDetail;

/// <summary>
/// Handles the contentNamespace detail operation.
/// </summary>
/// <param name="contentNamespaceRepository"></param>
public class GetNamespaceDetailQueryHandler(IFulowRepositoryBase<Namespace> contentNamespaceRepository) : IInterceptable, IQueryHandler<GetNamespaceDetailQuery, NamespaceDetailDto>
{
    private readonly IFulowRepositoryBase<Namespace> _contentNamespaceRepository = contentNamespaceRepository;

    /// <inheritdoc/>
    public async Task<Response<NamespaceDetailDto>> Handle(GetNamespaceDetailQuery request, CancellationToken cancellationToken)
    {
        var contentNamespace = await _contentNamespaceRepository.GetByIdAsync(request.NamespaceId, projection: NamespaceDetailDto.Projection, cancellationToken: cancellationToken);

        if (contentNamespace == null)
            return Response<NamespaceDetailDto>.Success(contentNamespace, MessageKey.NamespaceNotFound, MessageType.Warning);

        return Response<NamespaceDetailDto>.Success(contentNamespace);
    }
}
