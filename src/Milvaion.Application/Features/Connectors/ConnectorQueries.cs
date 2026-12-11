using Microsoft.AspNetCore.Http;
using Milvaion.Application.Connectors;
using Milvaion.Application.Dtos.ConnectorDtos;
using Milvaion.Application.Features.Ai.Connections;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Components.Rest.Request;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Connectors;

/// <summary>
/// The connectors of the current project: built-in ones first, then imported ones.
/// </summary>
public record GetConnectorsQuery : IQuery<List<ConnectorDto>>;

/// <summary>
/// Handles the catalog.
/// </summary>
public class GetConnectorsQueryHandler(IMilvaionRepositoryBase<Connector> connectorRepository) : IInterceptable, IQueryHandler<GetConnectorsQuery, List<ConnectorDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<ConnectorDto>>> Handle(GetConnectorsQuery request, CancellationToken cancellationToken)
    {
        var rows = await connectorRepository.GetAllAsync(projection: c => new Connector { Id = c.Id, Key = c.Key, Name = c.Name, Version = c.Version, Definition = c.Definition }, cancellationToken: cancellationToken);

        List<ConnectorDto> connectors = [.. BuiltInConnectors.All.Select(c => new ConnectorDto { IsBuiltIn = true, Versions = [c.Version], Definition = c })];

        connectors.AddRange(rows.GroupBy(r => r.Key).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new ConnectorDto
        {
            Versions = [.. g.Select(r => r.Version).OrderDescending()],
            Definition = ConnectorConnectionRules.Read(g.MaxBy(r => r.Version))
        }));

        return Response<List<ConnectorDto>>.Success(connectors);
    }
}

/// <summary>
/// Lists the connections of the current project.
/// </summary>
public record GetConnectorConnectionListQuery : ListRequest, IListRequestQuery<ConnectorConnectionListDto>;

/// <summary>
/// Handles the connection list.
/// </summary>
public class GetConnectorConnectionListQueryHandler(IMilvaionRepositoryBase<ConnectorConnection> connectionRepository) : IInterceptable, IListQueryHandler<GetConnectorConnectionListQuery, ConnectorConnectionListDto>
{
    /// <inheritdoc/>
    public Task<ListResponse<ConnectorConnectionListDto>> Handle(GetConnectorConnectionListQuery request, CancellationToken cancellationToken)
        => connectionRepository.GetAllAsync(request, projection: ConnectorConnectionListDto.Projection, cancellationToken: cancellationToken);
}

/// <summary>
/// Reports what the caller may do on the connectors page.
/// </summary>
public record GetConnectorSettingsQuery : IQuery<ConnectorSettingsDto>;

/// <summary>
/// Handles <see cref="GetConnectorSettingsQuery"/>.
/// </summary>
public class GetConnectorSettingsQueryHandler(IHttpContextAccessor httpContextAccessor, Microsoft.Extensions.Options.IOptions<ConnectorOAuthOptions> oauthOptions) : IInterceptable, IQueryHandler<GetConnectorSettingsQuery, ConnectorSettingsDto>
{
    /// <inheritdoc/>
    public Task<Response<ConnectorSettingsDto>> Handle(GetConnectorSettingsQuery request, CancellationToken cancellationToken)
    {
        var oauth = oauthOptions.Value;

        return Task.FromResult(Response<ConnectorSettingsDto>.Success(new ConnectorSettingsDto
        {
            CanChooseSecretTarget = httpContextAccessor.CanChooseSecretTarget(),
            OAuthProviders = [.. (oauth.Providers ?? []).Where(p => !string.IsNullOrWhiteSpace(p.Value?.ClientId)).Select(p => p.Key.ToLowerInvariant()).Order()],
            OAuthCallbackUrl = string.IsNullOrWhiteSpace(oauth.CallbackBaseUrl) ? null : oauth.CallbackBaseUrl.Trim().TrimEnd('/') + IConnectorOAuthService.CallbackPath,
        }));
    }
}
