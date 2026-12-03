using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Identity.Abstract;
using Milvasoft.Identity.Concrete.Options;
using Milvasoft.Identity.TokenProvider;
using Milvasoft.Interception.Ef.Transaction;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Users.UpdateUser;

/// <summary>
/// Handles the update of the user.
/// </summary>
/// <param name="UserRepository"></param>
/// <param name="UserRoleRelationRepository"></param>
/// <param name="UserSessionRepository"></param>
/// <param name="UserSessionHistoriesRepository"></param>
/// <param name="MilvaIdentityOptions"></param>
/// <param name="MilvaUserManager"></param>
/// <param name="MilvaPasswordHasher"></param>
/// <param name="PrivilegeGuard"></param>
/// <param name="ExternalIdentityService"></param>
[Log]
[Transaction]
[UserActivityTrack(UserActivity.UpdateUser)]
public record UpdateUserCommandHandler(IMilvaionRepositoryBase<User> UserRepository,
                                       IMilvaionRepositoryBase<UserRoleRelation> UserRoleRelationRepository,
                                       IMilvaionRepositoryBase<UserSession> UserSessionRepository,
                                       IMilvaionRepositoryBase<UserSessionHistory> UserSessionHistoriesRepository,
                                       Lazy<MilvaIdentityOptions> MilvaIdentityOptions,
                                       Lazy<IMilvaUserManager<User, int>> MilvaUserManager,
                                       Lazy<IMilvaPasswordHasher> MilvaPasswordHasher,
                                       IPrivilegeGuard PrivilegeGuard,
                                       IExternalIdentityService ExternalIdentityService,
                                       IMilvaionRepositoryBase<Role> RoleRepository = null) : IInterceptable, ICommandHandler<UpdateUserCommand, int>
{
    private readonly IMilvaionRepositoryBase<User> _userRepository = UserRepository;
    private readonly IMilvaionRepositoryBase<UserRoleRelation> _userRoleRelationRepository = UserRoleRelationRepository;
    private readonly IMilvaionRepositoryBase<UserSession> _userSessionRepository = UserSessionRepository;
    private readonly IMilvaionRepositoryBase<UserSessionHistory> _userSessionHistoriesRepository = UserSessionHistoriesRepository;
    private readonly Lazy<MilvaIdentityOptions> _milvaIdentityOptions = MilvaIdentityOptions;
    private readonly Lazy<IMilvaPasswordHasher> _milvaPasswordHasher = MilvaPasswordHasher;
    private readonly Lazy<IMilvaUserManager<User, int>> _milvaUserManager = MilvaUserManager;
    private readonly IPrivilegeGuard _privilegeGuard = PrivilegeGuard;
    private readonly IExternalIdentityService _externalIdentityService = ExternalIdentityService;

    /// <summary>Milvaion has no other way to keep an external user out, so their lock lasts until it is removed.</summary>
    private const int _externalLockYears = 100;

    /// <inheritdoc/>
    public async Task<Response<int>> Handle(UpdateUserCommand request, CancellationToken cancellationToken)
    {
        // Externally owned users: identity, password and role membership are owned by the provider. The UI sends those fields anyway, so instead of rejecting we ignore them here and apply only the Milvaion-owned fields (notification preferences and the lock).
        var existing = await _userRepository.GetByIdAsync(request.Id, projection: u => new User { Id = u.Id, Provider = u.Provider }, cancellationToken: cancellationToken);

        if (existing is null)
            return Response<int>.Error(default, MessageKey.UserNotFound);

        if (existing.Provider != ExternalProvider.Local)
        {
            request.Name = default;
            request.Surname = default;
            request.NewPassword = default;
            request.RoleIdList = default;
        }

        // A password reset on a super admin is a takeover, so this covers every update and not just role changes.
        await _privilegeGuard.EnsureCanManageUserAsync(request.Id, cancellationToken);

        if (request.RoleIdList.IsUpdated)
        {
            await _privilegeGuard.EnsureCanChangeUserRolesAsync(request.Id, request.RoleIdList.Value, cancellationToken);

            if (RoleRepository is not null && await Roles.RoleScopeRules.CheckUserRolesAsync(RoleRepository, request.RoleIdList.Value, cancellationToken) is { } roleError)
                return Response<int>.Error(default, roleError);
        }

        var setPropertyBuilder = _userRepository.GetUpdatablePropertiesBuilder(request);

        if (request.Lockout.IsUpdated)
        {
            if (request.Lockout.Value)
                setPropertyBuilder.SetPropertyValue(u => u.LockoutEnd, existing.Provider == ExternalProvider.Local
                    ? DateTimeOffset.UtcNow.AddMinutes(_milvaIdentityOptions.Value.Lockout.DefaultLockoutMinute)
                    : DateTimeOffset.UtcNow.AddYears(_externalLockYears));
            else
                setPropertyBuilder.SetPropertyValue(u => u.LockoutEnd, null).SetPropertyValue(u => u.AccessFailedCount, 0);
        }

        if (request.NewPassword.IsUpdated)
        {
            var errorMessage = _milvaUserManager.Value.ValidatePassword(request.NewPassword.Value);

            if (errorMessage != null)
                return Response<int>.Error(0, errorMessage);

            var hashedPassword = _milvaPasswordHasher.Value.HashPassword(request.NewPassword.Value);

            // A new password invalidates the user tokens and codes issued before it (same as IMilvaUserManager.SetPasswordHash).
            setPropertyBuilder.SetPropertyValue(u => u.PasswordHash, hashedPassword)
                              .SetPropertyValue(u => u.SecurityStamp, UserSecurityStamp.NewStamp());
        }

        await _userRepository.ExecuteUpdateAsync(request.Id, setPropertyBuilder, cancellationToken: cancellationToken);

        if (request.RoleIdList.IsUpdated)
        {
            await _userRoleRelationRepository.ExecuteDeleteAsync(rl => rl.UserId == request.Id, cancellationToken: cancellationToken);

            var addedEntities = request.RoleIdList.Value?.Distinct()
                                                         .Select(roleId => new UserRoleRelation { RoleId = roleId, UserId = request.Id })
                                                         .ToList();

            if (addedEntities?.Count > 0)
                await _userRoleRelationRepository.BulkAddAsync(addedEntities, null, cancellationToken);
        }

        // Anything that changes what the user may do, or whether they may be here at all, ends their existing sessions.
        if (request.RoleIdList.IsUpdated || request.NewPassword.IsUpdated || (request.Lockout.IsUpdated && request.Lockout.Value))
        {
            var user = await _userRepository.GetByIdAsync(request.Id, projection: User.Projections.UpdateUserWithSessions, cancellationToken: cancellationToken);

            await _userSessionRepository.ExecuteDeleteAsync(UserSession.Conditions.DeleteAllSessions(user.UserName), cancellationToken: cancellationToken);
            await _userSessionHistoriesRepository.BulkAddAsync([.. user.Sessions?.Select(s => new UserSessionHistory(s))], cancellationToken: cancellationToken);
        }

        // The claims of an OIDC user are cached.
        if (request.Lockout.IsUpdated && existing.Provider == ExternalProvider.Oidc)
            await _externalIdentityService.InvalidateAllAsync(cancellationToken);

        return Response<int>.Success(request.Id);
    }
}
