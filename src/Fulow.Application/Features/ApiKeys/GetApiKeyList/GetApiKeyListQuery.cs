using Fulow.Application.Dtos.ApiKeyDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.Request;

namespace Fulow.Application.Features.ApiKeys.GetApiKeyList;

/// <summary>
/// Data transfer object for api key list.
/// </summary>
public record GetApiKeyListQuery : ListRequest, IListRequestQuery<ApiKeyListDto>
{
}
