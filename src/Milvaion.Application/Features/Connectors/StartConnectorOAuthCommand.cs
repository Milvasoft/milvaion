using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using Milvaion.Application.Connectors;
using Milvaion.Application.Features.Ai.Connections;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Connectors;

/// <summary>
/// Starts signing a connection in with OAuth 2. Returns the address of the provider's sign-in page. Needs
/// <see cref="AiConnectionSecretAccess.RequiredPermission"/> too, because the sign-in decides the secret the connection sends.
/// </summary>
public record StartConnectorOAuthCommand : ICommand<string>
{
    /// <summary>Id of the connection.</summary>
    public Guid ConnectionId { get; set; }

    /// <summary>Key of the OAuth 2 scheme. Empty uses the connector's first one.</summary>
    public string Auth { get; set; }

    /// <summary>Where the user goes after the sign-in: an http or https address. Empty goes to the API's own address.</summary>
    public string ReturnUrl { get; set; }
}

/// <summary>
/// Handles <see cref="StartConnectorOAuthCommand"/>.
/// </summary>
[UserActivityTrack(UserActivity.UpdateConnectorConnection, RecordRequest = false)]
public record StartConnectorOAuthCommandHandler(IMilvaionRepositoryBase<ConnectorConnection> ConnectionRepository,
                                                IMilvaionRepositoryBase<Connector> ConnectorRepository,
                                                IConnectorOAuthService OAuthService,
                                                IOptions<ConnectorOAuthOptions> Options,
                                                IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<StartConnectorOAuthCommand, string>
{
    /// <inheritdoc/>
    public async Task<Response<string>> Handle(StartConnectorOAuthCommand request, CancellationToken cancellationToken)
    {
        if (!HttpContextAccessor.CanChooseSecretTarget())
            return Response<string>.Error(null, ConnectorConnectionFields.MissingPermissionMessage);

        var connection = await ConnectionRepository.GetByIdAsync(request.ConnectionId, cancellationToken: cancellationToken);

        if (connection is null)
            return Response<string>.Error(null, "Connection not found.");

        var (connector, _) = await ConnectorRepository.FindNewestAsync(connection.ConnectorKey, cancellationToken);

        var auth = connector?.Auth.Find(a => a.Type == ConnectorAuthType.OAuth2 && (string.IsNullOrWhiteSpace(request.Auth) || a.Key == request.Auth.Trim()));

        if (auth is null)
            return Response<string>.Error(null, "The connector has no sign-in of that name.");

        string returnUrl = null;

        if (!string.IsNullOrWhiteSpace(request.ReturnUrl))
        {
            if (!Uri.TryCreate(request.ReturnUrl.Trim(), UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo))
                return Response<string>.Error(null, "The return address must be an http or https address.");

            returnUrl = uri.ToString();
        }

        var httpRequest = HttpContextAccessor.HttpContext?.Request;
        var callbackBase = string.IsNullOrWhiteSpace(Options.Value.CallbackBaseUrl)
            ? (httpRequest == null ? null : $"{httpRequest.Scheme}://{httpRequest.Host}{httpRequest.PathBase}")
            : Options.Value.CallbackBaseUrl.Trim().TrimEnd('/');

        if (callbackBase == null)
            return Response<string>.Error(null, "The public address of the API is not known. Set MilvaionConfig:Connectors:OAuth:CallbackBaseUrl.");

        try
        {
            return Response<string>.Success(await OAuthService.StartAsync(connection, auth, callbackBase, returnUrl, cancellationToken));
        }
        catch (ConnectorException ex)
        {
            return Response<string>.Error(null, ex.Message);
        }
    }
}
