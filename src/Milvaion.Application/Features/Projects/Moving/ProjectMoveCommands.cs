using Milvasoft.Core.Abstractions.Localization;
using Milvaion.Application.Dtos.ProjectDtos;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Projects.Moving;

/// <summary>
/// Works out what moving jobs and workflows to another project takes and what stops it, without changing anything.
/// </summary>
public record PlanProjectMoveQuery : ProjectMoveRequest, IQuery<ProjectMovePlanDto>;

/// <summary>
/// Moves jobs and workflows to another project with their history, when nothing stops it.
/// </summary>
public record MoveProjectResourcesCommand : ProjectMoveRequest, ICommand<ProjectMovePlanDto>;

/// <summary>
/// Handles the plan.
/// </summary>
public class PlanProjectMoveQueryHandler(IProjectAdministration administration, IMilvaLocalizer localizer = null) : IInterceptable, IQueryHandler<PlanProjectMoveQuery, ProjectMovePlanDto>
{
    /// <inheritdoc/>
    public async Task<Response<ProjectMovePlanDto>> Handle(PlanProjectMoveQuery request, CancellationToken cancellationToken)
    {
        var snapshot = await administration.LoadMoveSnapshotAsync(request.SourceProjectId, request.TargetProjectId, cancellationToken);

        return Response<ProjectMovePlanDto>.Success(ProjectMovePlanner.Plan(request, snapshot, localizer));
    }
}

/// <summary>
/// Handles the move. A move that something stops changes nothing and answers with the plan and its blockers.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.MoveProjectResources)]
public class MoveProjectResourcesCommandHandler(IProjectAdministration administration) : IInterceptable, ICommandHandler<MoveProjectResourcesCommand, ProjectMovePlanDto>
{
    /// <inheritdoc/>
    public async Task<Response<ProjectMovePlanDto>> Handle(MoveProjectResourcesCommand request, CancellationToken cancellationToken)
    {
        var plan = await administration.MoveAsync(request, cancellationToken);

        if (!plan.Moved)
            return Response<ProjectMovePlanDto>.Error(plan, plan.Blockers.Count > 0 ? string.Join(" ", plan.Blockers.Select(b => string.IsNullOrEmpty(b.Name) ? b.Message : $"{b.Name}: {b.Message}")) : "Nothing was moved.");

        return Response<ProjectMovePlanDto>.Success(plan);
    }
}
