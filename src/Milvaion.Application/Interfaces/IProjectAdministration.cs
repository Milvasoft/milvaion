using Milvaion.Application.Dtos.ProjectDtos;
using Milvaion.Application.Features.Projects.Moving;

namespace Milvaion.Application.Interfaces;

/// <summary>
/// Work on projects that spans every table of a project: counting what it holds, deleting it with its data, and moving
/// jobs and workflows between projects. Runs across projects, so callers check permissions first.
/// </summary>
public interface IProjectAdministration
{
    /// <summary>
    /// What each project holds. <paramref name="countHistory"/> also counts executions and runs, which costs more on
    /// large installations.
    /// </summary>
    Task<Dictionary<int, ProjectUsageDto>> GetUsageAsync(IReadOnlyCollection<int> projectIds, bool countHistory, CancellationToken cancellationToken = default);

    /// <summary>
    /// Loads what <see cref="ProjectMovePlanner"/> needs to plan a move between the two projects.
    /// </summary>
    Task<ProjectMoveSnapshot> LoadMoveSnapshotAsync(int sourceProjectId, int targetProjectId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Plans the move again and carries it out in one transaction when nothing blocks it. Returns the plan either way.
    /// </summary>
    Task<ProjectMovePlanDto> MoveAsync(ProjectMoveRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes the project and everything it holds. Its memberships go with it; activity log entries stay without a project.
    /// </summary>
    Task DeleteProjectAsync(int projectId, CancellationToken cancellationToken = default);
}
