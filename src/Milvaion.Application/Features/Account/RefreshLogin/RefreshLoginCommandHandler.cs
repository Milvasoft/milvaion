using Microsoft.AspNetCore.Http;
using Milvaion.Application.Dtos.AccountDtos;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Ef.Transaction;

namespace Milvaion.Application.Features.Account.RefreshLogin;

/// <summary>
/// Handles the RefreshLoginCommand and refreshes the user's login token.
/// </summary>
[Transaction]
public record RefreshLoginCommandHandler(IMilvaionRepositoryBase<User> UserRepository,
                                         IAccountManager AccountManager,
                                         IIdentityProviderRegistry IdentityProviderRegistry,
                                         IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<RefreshLoginCommand, LoginResponseDto>
{
    private readonly IMilvaionRepositoryBase<User> _userRepository = UserRepository;
    private readonly IAccountManager _accountManager = AccountManager;
    private readonly IIdentityProviderRegistry _identityProviderRegistry = IdentityProviderRegistry;
    private readonly IHttpContextAccessor _httpContextAccessor = HttpContextAccessor;

    /// <inheritdoc/>
    public async Task<Response<LoginResponseDto>> Handle(RefreshLoginCommand request, CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetFirstOrDefaultAsync(i => i.UserName == request.UserName, User.Projections.Login, cancellationToken: cancellationToken);

        if (user == null || user.IsDeleted || user.LockoutEnd > DateTimeOffset.UtcNow)
            return Response<LoginResponseDto>.Error(null, MessageKey.Unauthorized);

        // A directory that was disabled or removed no longer vouches for its users.
        if (user.Provider == ExternalProvider.Ldap)
        {
            var ldap = (await _identityProviderRegistry.GetAsync(cancellationToken)).UsableLdap?.Ldap;

            if (ldap is null || !string.Equals(user.Issuer, ldap.Host, StringComparison.OrdinalIgnoreCase))
                return Response<LoginResponseDto>.Error(null, MessageKey.Unauthorized);
        }

        var refreshTokenHash = UserSession.HashToken(request.RefreshToken);

        var relatedSession = user.Sessions.Find(s => refreshTokenHash != null && s.RefreshToken == refreshTokenHash && s.DeviceId == request.DeviceId);

        var currentToken = _httpContextAccessor.GetTokenFromHeader();

        if (relatedSession == null || !UserSession.TokenMatches(relatedSession.AccessToken, currentToken))
            return Response<LoginResponseDto>.Error(null, MessageKey.Unauthorized);

        if (relatedSession.ExpiryDate < DateTime.UtcNow)
            return Response<LoginResponseDto>.Error(null, MessageKey.SessionTimeout);

        var tokenModel = await _accountManager.LoginAsync(user, request.DeviceId, cancellationToken);

        var loginResponse = new LoginResponseDto
        {
            Id = user.Id,
            Token = tokenModel
        };

        return Response<LoginResponseDto>.Success(loginResponse);
    }
}
