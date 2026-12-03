namespace Milvaion.Application.Dtos.ProjectDtos;

/// <summary>
/// Kinds of resources a move looks at.
/// </summary>
public enum ProjectMoveResourceKind
{
    /// <summary>A job.</summary>
    Job = 0,

    /// <summary>A workflow.</summary>
    Workflow = 1,

    /// <summary>A project secret, referenced as <c>{{secret:name}}</c>.</summary>
    Secret = 2,

    /// <summary>An AI connection, referenced by name.</summary>
    AiConnection = 3,

    /// <summary>A connector connection, referenced by name.</summary>
    ConnectorConnection = 4,

    /// <summary>An imported connector, referenced by its key.</summary>
    Connector = 5,

    /// <summary>An exclusion calendar.</summary>
    Calendar = 6,

    /// <summary>A notification channel of an Approval step.</summary>
    NotificationChannel = 7
}

/// <summary>
/// What happens to a resource that moved jobs or workflows refer to by name.
/// </summary>
public enum ProjectMoveDependencyStatus
{
    /// <summary>The target project has one of the same name, which the moved resources use from then on.</summary>
    InTarget = 0,

    /// <summary>It is copied into the target project. The source keeps its own.</summary>
    Copy = 1,

    /// <summary>The target has none and it is not copied: the move is refused.</summary>
    Missing = 2,

    /// <summary>It is instance-wide (a global channel or a built-in connector) and works in every project.</summary>
    Global = 3
}

/// <summary>
/// Which jobs and workflows to move, from where and to where.
/// </summary>
public record ProjectMoveRequest
{
    /// <summary>Project the resources are in.</summary>
    public int SourceProjectId { get; set; }

    /// <summary>Project to move them to.</summary>
    public int TargetProjectId { get; set; }

    /// <summary>Jobs to move, with their executions, logs and failures.</summary>
    public List<Guid> JobIds { get; set; } = [];

    /// <summary>Workflows to move, with their runs and triggers. The jobs and workflows they use move with them.</summary>
    public List<Guid> WorkflowIds { get; set; } = [];

    /// <summary>
    /// Copy the secrets, AI connections, connector connections and calendars the target lacks. Without it, a missing
    /// one refuses the move.
    /// </summary>
    public bool CopyMissingDependencies { get; set; }
}

/// <summary>
/// What a move would do, or did.
/// </summary>
public class ProjectMovePlanDto
{
    /// <summary>Source project.</summary>
    public int SourceProjectId { get; set; }

    /// <summary>Target project.</summary>
    public int TargetProjectId { get; set; }

    /// <summary>Jobs that move: the chosen ones and the ones the moved workflows use.</summary>
    public List<ProjectMoveItemDto> Jobs { get; set; } = [];

    /// <summary>Workflows that move: the chosen ones and the ones they run as sub-workflows.</summary>
    public List<ProjectMoveItemDto> Workflows { get; set; } = [];

    /// <summary>What the moved resources refer to by name, and what happens to each.</summary>
    public List<ProjectMoveDependencyDto> Dependencies { get; set; } = [];

    /// <summary>Why the move cannot be done. Empty when it can.</summary>
    public List<ProjectMoveProblemDto> Blockers { get; set; } = [];

    /// <summary>Things to know that do not stop the move.</summary>
    public List<string> Warnings { get; set; } = [];

    /// <summary>Executions of the moved jobs, which move with them.</summary>
    public long Occurrences { get; set; }

    /// <summary>Runs of the moved workflows, which move with them.</summary>
    public long WorkflowRuns { get; set; }

    /// <summary>True when nothing blocks the move.</summary>
    public bool CanMove => Blockers.Count == 0 && (Jobs.Count > 0 || Workflows.Count > 0);

    /// <summary>True once the move was carried out.</summary>
    public bool Moved { get; set; }
}

/// <summary>
/// A job or workflow in a move.
/// </summary>
public class ProjectMoveItemDto
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>Why it moves: null when it was chosen, otherwise what pulls it in.</summary>
    public string Reason { get; set; }
}

/// <summary>
/// A resource the moved ones refer to by name.
/// </summary>
public class ProjectMoveDependencyDto
{
    /// <summary>Kind.</summary>
    public ProjectMoveResourceKind Kind { get; set; }

    /// <summary>Name (the key of a connector).</summary>
    public string Name { get; set; }

    /// <summary>What happens to it.</summary>
    public ProjectMoveDependencyStatus Status { get; set; }

    /// <summary>The moved resources that use it.</summary>
    public List<string> UsedBy { get; set; } = [];
}

/// <summary>
/// Something that stops a move.
/// </summary>
public class ProjectMoveProblemDto
{
    /// <summary>Kind of the resource it is about.</summary>
    public ProjectMoveResourceKind Kind { get; set; }

    /// <summary>Name of the resource it is about.</summary>
    public string Name { get; set; }

    /// <summary>What is wrong and what to do about it.</summary>
    public string Message { get; set; }
}
