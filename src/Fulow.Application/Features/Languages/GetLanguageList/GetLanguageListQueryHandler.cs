using Fulow.Application.Dtos.ContentManagementDtos.LanguageDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Fulow.Application.Features.Languages.GetLanguageList;

/// <summary>
/// Handles the language list operation.
/// </summary>
/// <param name="languageRepository"></param>
public class GetLanguageListQueryHandler(IFulowRepositoryBase<Language> languageRepository) : IInterceptable, IListQueryHandler<GetLanguageListQuery, LanguageDto>
{
    private readonly IFulowRepositoryBase<Language> _languageRepository = languageRepository;

    /// <inheritdoc/>
    public async Task<ListResponse<LanguageDto>> Handle(GetLanguageListQuery request, CancellationToken cancellationToken)
    {
        var response = await _languageRepository.GetAllAsync(request, projection: LanguageDto.Projection, cancellationToken: cancellationToken);

        return response;
    }
}
