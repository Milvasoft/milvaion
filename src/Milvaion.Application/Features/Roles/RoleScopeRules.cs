namespace Milvaion.Application.Features.Roles;

/// <summary>
/// What each role scope may hold and where it may be given.
/// </summary>
/// <remarks>
/// A project role holds project permissions only and is given through project memberships. An instance role is given to
/// users directly; its project permissions apply in the Default project.
/// </remarks>
public static class RoleScopeRules
{
    /// <summary>
    /// Why a role of <paramref name="scope"/> cannot hold <paramref name="permissionIds"/>, or null.
    /// </summary>
    public static async Task<string> CheckPermissionsAsync(IMilvaionRepositoryBase<Permission> permissionRepository, RoleScope scope, IEnumerable<int> permissionIds, CancellationToken cancellationToken)
    {
        if (scope != RoleScope.Project)
            return null;

        var ids = (permissionIds ?? []).Distinct().ToList();

        if (ids.Count == 0)
            return null;

        var permissions = await permissionRepository.GetAllAsync(condition: p => ids.Contains(p.Id),
                                                                 projection: p => new Permission { Id = p.Id, Name = p.Name, PermissionGroup = p.PermissionGroup },
                                                                 cancellationToken: cancellationToken);

        var instance = permissions.Select(p => p.FormatPermissionAndGroup()).Where(p => !PermissionScopes.IsProjectPermission(p)).ToList();

        return instance.Count == 0 ? null : $"A project role holds project permissions only. Remove {string.Join(", ", instance.Take(5))}{(instance.Count > 5 ? " and others" : string.Empty)}, or make it an instance role.";
    }

    /// <summary>
    /// Why the roles cannot be given to a user directly, or null: project roles are given through project memberships.
    /// </summary>
    public static async Task<string> CheckUserRolesAsync(IMilvaionRepositoryBase<Role> roleRepository, IEnumerable<int> roleIds, CancellationToken cancellationToken)
    {
        var ids = (roleIds ?? []).Distinct().ToList();

        if (ids.Count == 0)
            return null;

        var projectRoles = await roleRepository.GetAllAsync(condition: r => ids.Contains(r.Id) && r.Scope == RoleScope.Project,
                                                            projection: r => new Role { Id = r.Id, Name = r.Name },
                                                            cancellationToken: cancellationToken);

        return projectRoles.Count == 0 ? null : $"{string.Join(", ", projectRoles.Select(r => r.Name))} {(projectRoles.Count == 1 ? "is a project role" : "are project roles")}. Give project roles through the members of a project.";
    }
}
