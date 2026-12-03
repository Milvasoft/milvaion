namespace Milvaion.Application.Features.Projects;

/// <summary>
/// The project roles every installation starts with. Created once at startup when no role of that name exists (a
/// deleted one included), so an admin can change or remove them for good.
/// </summary>
public static class ProjectRoleSeeds
{
    /// <summary>Every project permission.</summary>
    public const string OwnerRoleName = "Project Owner";

    /// <summary>Works with jobs, workflows and their configuration; does not manage members, API keys, channels or budgets.</summary>
    public const string EditorRoleName = "Project Editor";

    /// <summary>Reads only.</summary>
    public const string ViewerRoleName = "Project Viewer";

    private static readonly HashSet<string> _notForEditors = new(StringComparer.Ordinal)
    {
        nameof(PermissionCatalog.ApiKeyManagement),
        nameof(PermissionCatalog.ProjectMemberManagement),
        nameof(PermissionCatalog.WorkerGateway),
        nameof(PermissionCatalog.NotificationChannelManagement),
        nameof(PermissionCatalog.AiBudgetManagement),
    };

    /// <summary>
    /// The seeded roles and whether each permission (group and name) belongs to it. Only project permissions are offered.
    /// </summary>
    public static IReadOnlyList<(string Name, Func<string, string, bool> Includes)> Roles { get; } =
    [
        (OwnerRoleName, (_, _) => true),
        (EditorRoleName, (group, _) => !_notForEditors.Contains(group)),
        (ViewerRoleName, (_, name) => name is "List" or "Detail"),
    ];
}
