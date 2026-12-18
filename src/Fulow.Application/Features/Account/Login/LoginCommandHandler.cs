using Fulow.Application.Dtos.AccountDtos;
using Fulow.Application.Features.Account.TwoFactor;
using Fulow.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Abstractions.Localization;
using Milvasoft.Identity.Abstract;
using Milvasoft.Interception.Ef.Transaction;

namespace Fulow.Application.Features.Account.Login;

/// <summary>
/// Handles the login command and performs the necessary operations.
/// </summary>
[Transaction]
[UserActivityTrack(UserActivity.Login, RecordRequest = false, ActorProperty = nameof(LoginCommand.UserName), FailureActivity = UserActivity.LoginFailed, TargetType = "User")]
public record LoginCommandHandler(IFulowRepositoryBase<User> UserRepository,
                                  IMilvaUserManager<User, int> MilvaUserManager,
                                  IAccountManager AccountManager,
                                  IUIService UIService,
                                  IMilvaLocalizer MilvaLocalizer,
                                  IIdentityProviderRegistry IdentityProviderRegistry,
                                  ILdapAuthenticator LdapAuthenticator,
                                  IExternalIdentityService ExternalIdentityService,
                                  Lazy<IMilvaPasswordHasher> PasswordHasher,
                                  ISecretCipher SecretCipher) : IInterceptable, ICommandHandler<LoginCommand, LoginResponseDto>
{
    private readonly IFulowRepositoryBase<User> _userRepository = UserRepository;
    private readonly IMilvaUserManager<User, int> _milvaUserManager = MilvaUserManager;
    private readonly IAccountManager _accountManager = AccountManager;
    private readonly IUIService _uiService = UIService;
    private readonly IMilvaLocalizer _milvaLocalizer = MilvaLocalizer;
    private readonly IIdentityProviderRegistry _identityProviderRegistry = IdentityProviderRegistry;
    private readonly ILdapAuthenticator _ldapAuthenticator = LdapAuthenticator;
    private readonly IExternalIdentityService _externalIdentityService = ExternalIdentityService;
    private readonly Lazy<IMilvaPasswordHasher> _passwordHasher = PasswordHasher;

    // A hash of a random password, made once with the same hasher settings as real hashes. Refusing an unknown or external
    // user verifies the password against it, so the refusal takes as long as a wrong password and does not reveal which names exist.
    private static string _dummyPasswordHash;

    /// <inheritdoc/>
    public async Task<Response<LoginResponseDto>> Handle(LoginCommand request, CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetFirstOrDefaultAsync(i => i.UserName == request.UserName, User.Projections.Login, cancellationToken: cancellationToken);

        // Directory-backed users verify their password against LDAP, not the local hash. This also covers the first login, when no shadow record exists yet.
        // Local users, such as the root user, never depend on the identity providers.
        if (user is null || user.Provider == ExternalProvider.Ldap)
        {
            var ldap = (await _identityProviderRegistry.GetAsync(cancellationToken)).UsableLdap;

            if (ldap is not null)
                return await HandleLdapLoginAsync(request, user, ldap, cancellationToken);
        }

        // Externally authenticated users (OIDC/LDAP) have no local password hash. LDAP is handled above; any
        // other external user must sign in through its provider. The root user has no hash either until the first-run setup
        // is finished. All are refused after the same hashing work as a wrong password.
        if (user == null || user.Provider != ExternalProvider.Local || string.IsNullOrEmpty(user.PasswordHash))
            return RefuseAfterDummyVerification(request.Password);

        var lockoutResponse = ValidateLockout(user, request.Password);

        if (lockoutResponse != null)
            return lockoutResponse;

        // If pass incorrect configures lockout and returns error message.
        var passwordCheckResponse = await CheckPasswordAsync(user, request.Password, cancellationToken);

        if (passwordCheckResponse != null)
            return passwordCheckResponse;

        if (user.TwoFactorEnabled && await CheckTwoFactorAsync(user, request.TwoFactorCode, cancellationToken) is { } twoFactorResponse)
            return twoFactorResponse;

        var tokenModel = await _accountManager.LoginAsync(user, request.DeviceId, cancellationToken);

        var loginResponse = new LoginResponseDto
        {
            Id = user.Id,
            Token = tokenModel
        };

        var permissions = user.RoleRelations.SelectMany(i => i.Role.RolePermissionRelations.Select(i => i.Permission));

        loginResponse.AccessibleMenuItems = await _uiService.GetAccessibleMenuItemsAsync(permissions, cancellationToken);
        loginResponse.PageInformations = await _uiService.GetPagesAccessibilityAsync(permissions.Select(p => p.FormatPermissionAndGroup()), cancellationToken);

        return Response<LoginResponseDto>.Success(loginResponse);
    }

    private Response<LoginResponseDto> RefuseAfterDummyVerification(string password)
    {
        var hasher = _passwordHasher.Value;

        _dummyPasswordHash ??= hasher.HashPassword(Guid.NewGuid().ToString("N"));

        hasher.VerifyHashedPasswordWithRehashCheck(_dummyPasswordHash, password ?? string.Empty);

        return Response<LoginResponseDto>.Error(null, MessageKey.InvalidCredentials);
    }

    private Response<LoginResponseDto> ValidateLockout(User user, string password)
    {
        var userLocked = _milvaUserManager.IsLockedOut(user);

        // If the user is locked out and the unlock date has passed.
        if (userLocked && DateTimeOffset.UtcNow > user.LockoutEnd.Value)
        {
            //We reset the duration of the locked user.
            _milvaUserManager.ConfigureLockout(user, false);

            userLocked = false;
        }

        // Only somebody who knows the password learns the account is locked; to everyone else it looks like a wrong password.
        if (userLocked)
            return _milvaUserManager.CheckPassword(user, password) ? PrepareLockoutResponse(user) : Response<LoginResponseDto>.Error(null, MessageKey.InvalidCredentials);

        return null;
    }

    private Response<LoginResponseDto> PrepareLockoutResponse(User user)
    {
        var remainingLockoutEnd = user.LockoutEnd - DateTimeOffset.UtcNow;

        string message;

        if (remainingLockoutEnd.Value.TotalHours >= 1)
            message = _milvaLocalizer[MessageKey.Locked, _milvaLocalizer[MessageKey.Hours, (int)remainingLockoutEnd.Value.TotalHours]];
        else if (remainingLockoutEnd.Value.Minutes > 0)
            message = _milvaLocalizer[MessageKey.Locked, _milvaLocalizer[MessageKey.Minutes, remainingLockoutEnd.Value.Minutes]];
        else
            message = _milvaLocalizer[MessageKey.Locked, _milvaLocalizer[MessageKey.Seconds, remainingLockoutEnd.Value.Seconds]];

        return Response<LoginResponseDto>.Error(null, message);
    }

    private async Task<Response<LoginResponseDto>> CheckPasswordAsync(User user, string password, CancellationToken cancellationToken = default)
    {
        var isPasswordTrue = _milvaUserManager.CheckPassword(user, password, out var rehashNeeded);

        Response<LoginResponseDto> response = null;

        // A hash created with weaker hasher settings (e.g. the old 10k iteration count) is upgraded on a successful sign-in.
        var passwordRehashed = false;

        if (!isPasswordTrue)
        {
            if (user.LockoutEnabled)
                _milvaUserManager.ConfigureLockout(user, true);

            // The same answer as for an unknown user, otherwise the response reveals which user names exist.
            response = Response<LoginResponseDto>.Error(null, MessageKey.InvalidCredentials);
        }
        else
        {
            // With a second step the sign-in is not done yet: the count goes on until the code is right too, otherwise the
            // password alone would allow endless guesses at the code.
            if (!user.TwoFactorEnabled)
            {
                user.AccessFailedCount = 0;
                user.LockoutEnd = null;
            }

            if (rehashNeeded)
                passwordRehashed = _milvaUserManager.RehashPassword(user, password);
        }

        if (user.UserName != GlobalConstant.RootUsername)
        {
            if (passwordRehashed)
                await _userRepository.UpdateAsync(user, cancellationToken, i => i.AccessFailedCount, i => i.LockoutEnd, i => i.PasswordHash);
            else
                await _userRepository.UpdateAsync(user, cancellationToken, i => i.AccessFailedCount, i => i.LockoutEnd);
        }
        else if (passwordRehashed)
            await _userRepository.UpdateAsync(user, cancellationToken, i => i.PasswordHash);

        return response;
    }

    /// <summary>
    /// The second step of a local account. Null when the code is right.
    /// </summary>
    private async Task<Response<LoginResponseDto>> CheckTwoFactorAsync(User user, string code, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(code))
            return Response<LoginResponseDto>.Success(new LoginResponseDto { TwoFactorRequired = true, ShouldLogActivity = false });

        bool accepted;

        try
        {
            accepted = TwoFactorCodes.Use(user, code, SecretCipher, DateTimeOffset.UtcNow);
        }
        catch (InvalidOperationException)
        {
            // The encryption key changed or is gone. A recovery code needs no key.
            return Response<LoginResponseDto>.Error(null, MessageKey.TwoFactorSecretUnreadable);
        }

        if (accepted)
        {
            user.AccessFailedCount = 0;
            user.LockoutEnd = null;
        }
        else
            // The root user counts here too: whoever gets this far knows its password.
            _milvaUserManager.ConfigureLockout(user, true);

        await _userRepository.UpdateAsync(user, cancellationToken, i => i.AccessFailedCount, i => i.LockoutEnd, i => i.TwoFactorLastStep, i => i.TwoFactorRecoveryCodes);

        return accepted ? null : Response<LoginResponseDto>.Error(null, MessageKey.TwoFactorWrongCode);
    }

    /// <summary>
    /// Authenticates against LDAP/Active Directory, provisions or refreshes the shadow user and its
    /// roles, then issues Fulow's own token exactly as a local login would. The directory owns the
    /// identity and group membership; the permissions of those roles are assigned in Fulow.
    /// </summary>
    private async Task<Response<LoginResponseDto>> HandleLdapLoginAsync(LoginCommand request, User existingUser, ResolvedIdentityProvider provider, CancellationToken cancellationToken)
    {
        var ldap = provider.Ldap;

        // The account belongs to another directory. Its password must not be sent to this one.
        if (existingUser is not null && !string.Equals(existingUser.Issuer, ldap.Host, StringComparison.OrdinalIgnoreCase))
            return Response<LoginResponseDto>.Error(null, MessageKey.InvalidCredentials);

        var ldapResult = await _ldapAuthenticator.AuthenticateAsync(ldap, request.UserName, request.Password, cancellationToken);

        if (!ldapResult.Success)
            return Response<LoginResponseDto>.Error(null, MessageKey.InvalidCredentials);

        var (roleNames, localRoleNames) = ldap.ResolveRoles(ldapResult.Groups);

        var descriptor = new ExternalIdentityDescriptor
        {
            Provider = ExternalProvider.Ldap,
            Issuer = existingUser?.Issuer ?? ldap.Host,
            RoleOwner = ldap.Host,
            OwnsUnassignedRoles = string.Equals(provider.Name, IdentityProviderSnapshot.ConfigurationLdapName, StringComparison.OrdinalIgnoreCase),
            Subject = ldapResult.Subject,
            UserName = request.UserName,
            Email = ldapResult.Email,
            Name = ldapResult.Name,
            Surname = ldapResult.Surname,
            RoleNames = roleNames,
            LocalRoleNames = localRoleNames,
            ProjectGrants = ldap.ResolveProjects(ldapResult.Groups)
        };

        await _externalIdentityService.ResolveAndBuildClaimsAsync(descriptor, cancellationToken);

        var user = await _userRepository.GetFirstOrDefaultAsync(u => u.Provider == ExternalProvider.Ldap && u.Issuer == descriptor.Issuer && u.ExternalSubject == descriptor.Subject,
                                                                User.Projections.Login,
                                                                cancellationToken: cancellationToken);

        if (user is null || user.LockoutEnd > DateTimeOffset.UtcNow)
            return Response<LoginResponseDto>.Error(null, MessageKey.InvalidCredentials);

        var tokenModel = await _accountManager.LoginAsync(user, request.DeviceId, cancellationToken);

        var loginResponse = new LoginResponseDto
        {
            Id = user.Id,
            Token = tokenModel
        };

        var permissions = user.RoleRelations.SelectMany(i => i.Role.RolePermissionRelations.Select(i => i.Permission));

        loginResponse.AccessibleMenuItems = await _uiService.GetAccessibleMenuItemsAsync(permissions, cancellationToken);
        loginResponse.PageInformations = await _uiService.GetPagesAccessibilityAsync(permissions.Select(p => p.FormatPermissionAndGroup()), cancellationToken);

        return Response<LoginResponseDto>.Success(loginResponse);
    }
}