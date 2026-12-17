using Fulow.Ai;
using Microsoft.EntityFrameworkCore;
using Fulow.Application.Dtos.AiConnectionDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Components.Rest.Request;
using Milvasoft.Core.Abstractions;
using System.Linq.Expressions;

namespace Fulow.Application.Features.Ai.Connections;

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
public class GetAiConnectionListQueryHandler(IFulowRepositoryBase<AiConnection> connectionRepository) : IInterceptable, IListQueryHandler<GetAiConnectionListQuery, AiConnectionListDto>
{
    /// <inheritdoc/>
    public async Task<ListResponse<AiConnectionListDto>> Handle(GetAiConnectionListQuery request, CancellationToken cancellationToken)
    {
        Expression<Func<AiConnection, bool>> predicate = null;

        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var searchTerm = request.SearchTerm.ToContainsPattern();

            predicate = c => EF.Functions.ILike(c.Name, searchTerm, FulowExtensions.LikeEscapeCharacter)
                             || EF.Functions.ILike(c.Description, searchTerm, FulowExtensions.LikeEscapeCharacter)
                             || EF.Functions.ILike(c.DefaultModel, searchTerm, FulowExtensions.LikeEscapeCharacter);
        }

        var response = await connectionRepository.GetAllAsync(request, condition: predicate, projection: AiConnectionListDto.Projection, cancellationToken: cancellationToken);

        foreach (var connection in response.Data ?? [])
            connection.Profile = AiModelProfileDto.From(ModelProfiles.For(connection.DefaultModel, connection.ContextWindow, connection.MaxTools,
                                                                          connection.JsonToolCalls is { } json ? (json ? AiToolCalling.Json : AiToolCalling.Native) : null,
                                                                          connection.SmallModel is { } small ? (small ? AiModelTier.Small : AiModelTier.Large) : null));

        return response;
    }
}
