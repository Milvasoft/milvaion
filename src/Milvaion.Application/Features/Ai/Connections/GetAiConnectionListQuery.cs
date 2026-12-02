using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Dtos.AiConnectionDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Components.Rest.Request;
using Milvasoft.Core.Abstractions;
using System.Linq.Expressions;

namespace Milvaion.Application.Features.Ai.Connections;

/// <summary>
/// Lists the AI connections of the current project.
/// </summary>
public record GetAiConnectionListQuery : ListRequest, IListRequestQuery<AiConnectionListDto>
{
    /// <summary>
    /// Free text search over names, descriptions and default models.
    /// </summary>
    public string SearchTerm { get; set; }
}

/// <summary>
/// Handles the connection list.
/// </summary>
public class GetAiConnectionListQueryHandler(IMilvaionRepositoryBase<AiConnection> connectionRepository) : IInterceptable, IListQueryHandler<GetAiConnectionListQuery, AiConnectionListDto>
{
    /// <inheritdoc/>
    public Task<ListResponse<AiConnectionListDto>> Handle(GetAiConnectionListQuery request, CancellationToken cancellationToken)
    {
        Expression<Func<AiConnection, bool>> predicate = null;

        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var searchTerm = request.SearchTerm.ToContainsPattern();

            predicate = c => EF.Functions.ILike(c.Name, searchTerm, MilvaionExtensions.LikeEscapeCharacter)
                             || EF.Functions.ILike(c.Description, searchTerm, MilvaionExtensions.LikeEscapeCharacter)
                             || EF.Functions.ILike(c.DefaultModel, searchTerm, MilvaionExtensions.LikeEscapeCharacter);
        }

        return connectionRepository.GetAllAsync(request, condition: predicate, projection: AiConnectionListDto.Projection, cancellationToken: cancellationToken);
    }
}
