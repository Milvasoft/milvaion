namespace Milvaion.Application.Dtos.ProjectDtos;

/// <summary>
/// A project as the projects page lists it.
/// </summary>
public class ProjectDto
{
    /// <summary>Id.</summary>
    public int Id { get; set; }

    /// <summary>Lowercase identifier used in the <c>X-Milvaion-Project</c> header. Never changes.</summary>
    public string Slug { get; set; }

    /// <summary>Display name.</summary>
    public string Name { get; set; }

    /// <summary>Description.</summary>
    public string Description { get; set; }

    /// <summary>Color of its badge, as <c>#rrggbb</c>, or null.</summary>
    public string Color { get; set; }

    /// <summary>True for the Default project.</summary>
    public bool IsDefault { get; set; }

    /// <summary>When it was archived, or null.</summary>
    public DateTime? ArchivedAt { get; set; }

    /// <summary>When it was created.</summary>
    public DateTime CreationDate { get; set; }

    /// <summary>Members with a membership in it.</summary>
    public int MemberCount { get; set; }

    /// <summary>What it holds. Null when not asked for.</summary>
    public ProjectUsageDto Usage { get; set; }
}

/// <summary>
/// What a project holds.
/// </summary>
public class ProjectUsageDto
{
    /// <summary>Jobs.</summary>
    public int Jobs { get; set; }

    /// <summary>Workflows.</summary>
    public int Workflows { get; set; }

    /// <summary>Executions of jobs.</summary>
    public long Occurrences { get; set; }

    /// <summary>Runs of workflows.</summary>
    public long WorkflowRuns { get; set; }

    /// <summary>Secrets.</summary>
    public int Secrets { get; set; }

    /// <summary>API keys, revoked ones included.</summary>
    public int ApiKeys { get; set; }

    /// <summary>AI connections, connector connections, imported connectors, calendars, budgets and channels.</summary>
    public int Other { get; set; }

    /// <summary>True when the project holds nothing that deleting it would lose.</summary>
    public bool IsEmpty => Jobs == 0 && Workflows == 0 && Occurrences == 0 && WorkflowRuns == 0 && Secrets == 0 && ApiKeys == 0 && Other == 0;
}

/// <summary>
/// The projects the signed-in caller can work in, for the project switcher.
/// </summary>
public class MyProjectsDto
{
    /// <summary>True when projects are on. While they are off every request runs in the Default project.</summary>
    public bool Enabled { get; set; }

    /// <summary>What decided <see cref="Enabled"/>: Default, Settings or Configuration.</summary>
    public ProjectsSwitchSource Source { get; set; }

    /// <summary>Slug of the project this request ran in.</summary>
    public string CurrentSlug { get; set; }

    /// <summary>True when the caller is a super admin, who sees every project.</summary>
    public bool IsSuperAdmin { get; set; }

    /// <summary>The projects, Default first.</summary>
    public List<MyProjectDto> Projects { get; set; } = [];
}

/// <summary>
/// A project the caller can work in, with what the caller may do there.
/// </summary>
public class MyProjectDto
{
    /// <summary>Id.</summary>
    public int Id { get; set; }

    /// <summary>Slug.</summary>
    public string Slug { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>Color, or null.</summary>
    public string Color { get; set; }

    /// <summary>True for the Default project.</summary>
    public bool IsDefault { get; set; }

    /// <summary>True when the project is archived and read-only.</summary>
    public bool IsArchived { get; set; }

    /// <summary>Name of the caller's project role there, or null (Default project through global roles, or super admin).</summary>
    public string Role { get; set; }

    /// <summary>The permissions the caller holds while working in this project: instance permissions and the project's.</summary>
    public List<string> Permissions { get; set; } = [];
}

/// <summary>
/// A member of a project.
/// </summary>
public class ProjectMemberDto
{
    /// <summary>Id of the user.</summary>
    public int UserId { get; set; }

    /// <summary>User name.</summary>
    public string UserName { get; set; }

    /// <summary>Full name.</summary>
    public string FullName { get; set; }

    /// <summary>E-mail.</summary>
    public string Email { get; set; }

    /// <summary>Id of the project role.</summary>
    public int RoleId { get; set; }

    /// <summary>Name of the project role.</summary>
    public string RoleName { get; set; }

    /// <summary>Where the membership comes from. Local ones are managed here; the others are replaced at every sign-in.</summary>
    public ExternalProvider Source { get; set; }
}

/// <summary>
/// A project role that can be given to members.
/// </summary>
public class ProjectRoleOptionDto
{
    /// <summary>Id.</summary>
    public int Id { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>How many permissions it holds.</summary>
    public int PermissionCount { get; set; }
}

/// <summary>
/// A user that can be added to a project.
/// </summary>
public class ProjectUserOptionDto
{
    /// <summary>Id.</summary>
    public int Id { get; set; }

    /// <summary>User name.</summary>
    public string UserName { get; set; }

    /// <summary>Full name.</summary>
    public string FullName { get; set; }
}
