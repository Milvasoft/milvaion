using Fulow.Application.Dtos.ContentManagementDtos.NamespaceDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.Request;

namespace Fulow.Application.Features.ContentManagement.Namespaces.GetNamespaceList;

/// <summary>
/// Data transfer object for contentNamespace list.
/// </summary>
public record GetNamespaceListQuery : ListRequest, IListRequestQuery<NamespaceListDto>
{
}