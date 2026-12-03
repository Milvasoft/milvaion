using Mapster;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Roles.CreateRole;

/// <summary>
/// Handles the creation of the role.
/// </summary>
/// <param name="RoleRepository"></param>
/// <param name="PrivilegeGuard"></param>
[Log]
[UserActivityTrack(UserActivity.CreateRole)]
public record CreateRoleCommandHandler(IMilvaionRepositoryBase<Role> RoleRepository, IPrivilegeGuard PrivilegeGuard, IMilvaionRepositoryBase<Permission> PermissionRepository = null) : IInterceptable, ICommandHandler<CreateRoleCommand, int>
{
    private readonly IMilvaionRepositoryBase<Role> _roleRepository = RoleRepository;
    private readonly IPrivilegeGuard _privilegeGuard = PrivilegeGuard;

    /// <inheritdoc/>
    public async Task<Response<int>> Handle(CreateRoleCommand request, CancellationToken cancellationToken)
    {
        if (!await _privilegeGuard.AllPermissionsExistAsync(request.PermissionIdList, cancellationToken))
            return Response<int>.Error(default, "One or more permissions do not exist.");

        await _privilegeGuard.EnsureCanGrantPermissionsAsync(request.PermissionIdList, cancellationToken);

        if (PermissionRepository is not null && await Roles.RoleScopeRules.CheckPermissionsAsync(PermissionRepository, request.Scope, request.PermissionIdList, cancellationToken) is { } scopeError)
            return Response<int>.Error(default, scopeError);

        var role = request.Adapt<Role>();

        role.Scope = request.Scope;

        role.RolePermissionRelations = request.PermissionIdList?.Distinct().Select(permissionId => new RolePermissionRelation { PermissionId = permissionId }).ToList();

        await _roleRepository.AddAsync(role, cancellationToken);

        return Response<int>.Success(role.Id);
    }
}
