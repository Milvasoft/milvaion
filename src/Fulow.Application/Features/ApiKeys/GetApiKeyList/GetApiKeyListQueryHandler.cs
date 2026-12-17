using Fulow.Application.Dtos.ApiKeyDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Fulow.Application.Features.ApiKeys.GetApiKeyList;

/// <summary>
/// Handles the api key list operation.
/// </summary>
/// <param name="apiKeyRepository"></param>
public class GetApiKeyListQueryHandler(IFulowRepositoryBase<FulowApiKey> apiKeyRepository) : IInterceptable, IListQueryHandler<GetApiKeyListQuery, ApiKeyListDto>
{
    private readonly IFulowRepositoryBase<FulowApiKey> _apiKeyRepository = apiKeyRepository;

    /// <inheritdoc/>
    public async Task<ListResponse<ApiKeyListDto>> Handle(GetApiKeyListQuery request, CancellationToken cancellationToken)
    {
        var response = await _apiKeyRepository.GetAllAsync(request, projection: ApiKeyListDto.Projection, cancellationToken: cancellationToken);

        return response;
    }
}
