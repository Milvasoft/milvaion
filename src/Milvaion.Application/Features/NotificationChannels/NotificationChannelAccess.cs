using Microsoft.AspNetCore.Http;

namespace Milvaion.Application.Features.NotificationChannels;

/// <summary>
/// Which channels the caller may see and manage: a super admin all of them, everybody else only those of the project the
/// request runs in. Global channels belong to the super admin, because they carry the messages of every project.
/// </summary>
public sealed class NotificationChannelAccess(IHttpContextAccessor httpContextAccessor, IProjectContext projectContext)
{
    /// <summary>
    /// True for a super admin.
    /// </summary>
    public bool IsSuperAdmin => httpContextAccessor.HttpContext?.User.IsInRole(PermissionCatalog.App.SuperAdmin) == true;

    /// <summary>
    /// The project of the request. Null when it has none.
    /// </summary>
    public int? ProjectId => projectContext.Kind == ProjectScopeKind.Resolved ? projectContext.ProjectId : null;

    /// <summary>
    /// Enters the scope in which the channels are read and written: every project for a super admin. Anybody else stays in
    /// the project of the request, where the project filter and the save rules apply as well.
    /// </summary>
    public IDisposable EnterScope() => IsSuperAdmin ? projectContext.EnterSystemScope() : null;

    /// <summary>
    /// True when the caller may see and manage a channel of <paramref name="channelProjectId"/> (null for a global one).
    /// Checked explicitly, because the project filter is off while projects are disabled.
    /// </summary>
    public bool Allows(int? channelProjectId) => IsSuperAdmin || (channelProjectId is not null && channelProjectId == ProjectId);
}
