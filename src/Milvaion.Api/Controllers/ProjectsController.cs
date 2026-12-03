using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Api.Utils;
using Milvaion.Application.Dtos.ProjectDtos;
using Milvaion.Application.Features.Projects;
using Milvaion.Application.Features.Projects.Moving;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Projects: the list, creating and changing them, archiving and deleting, their members, moving jobs and workflows
/// between them, and the switch that turns projects on.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class ProjectsController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// The projects the caller can work in, with the caller's permissions in each, and whether projects are on.
    /// </summary>
    [HttpGet("mine")]
    public Task<Response<MyProjectsDto>> GetMyProjectsAsync(CancellationToken cancellation) => _mediator.Send(new GetMyProjectsQuery(), cancellation);

    /// <summary>
    /// Every project, with what it holds.
    /// </summary>
    [Auth(PermissionCatalog.ProjectManagement.List)]
    [HttpGet]
    public Task<Response<List<ProjectDto>>> GetProjectsAsync([FromQuery] GetProjectListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// One project, executions and runs counted.
    /// </summary>
    [Auth(PermissionCatalog.ProjectManagement.List)]
    [HttpGet("project")]
    public Task<Response<ProjectDto>> GetProjectAsync([FromQuery] GetProjectDetailQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Creates a project.
    /// </summary>
    [Auth(PermissionCatalog.ProjectManagement.Create)]
    [HttpPost("project")]
    public Task<Response<int>> CreateProjectAsync(CreateProjectCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Changes the name, description and color of a project. The slug never changes.
    /// </summary>
    [Auth(PermissionCatalog.ProjectManagement.Update)]
    [HttpPut("project")]
    public Task<Response<int>> UpdateProjectAsync(UpdateProjectCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Archives a project: read-only, schedules paused.
    /// </summary>
    [Auth(PermissionCatalog.ProjectManagement.Archive)]
    [HttpPut("project/archive")]
    public Task<Response<int>> ArchiveProjectAsync(ArchiveProjectCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Restores an archived project.
    /// </summary>
    [Auth(PermissionCatalog.ProjectManagement.Archive)]
    [HttpPut("project/restore")]
    public Task<Response<int>> RestoreProjectAsync(RestoreProjectCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes a project. One that holds data must be archived and its slug repeated in <c>confirmSlug</c>.
    /// </summary>
    [Auth(PermissionCatalog.ProjectManagement.Delete)]
    [HttpDelete("project")]
    public Task<Response<int>> DeleteProjectAsync([FromQuery] DeleteProjectCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// The members of a project. Needs ProjectManagement.List, or ProjectMemberManagement.List in that project.
    /// </summary>
    [Auth(PermissionCatalog.ProjectManagement.List, PermissionCatalog.ProjectMemberManagement.List)]
    [HttpGet("project/members")]
    public Task<Response<List<ProjectMemberDto>>> GetMembersAsync([FromQuery] GetProjectMembersQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Adds a member or changes a member's project role. Needs ProjectManagement.Update, or ProjectMemberManagement.Update in that project.
    /// </summary>
    [Auth(PermissionCatalog.ProjectManagement.Update, PermissionCatalog.ProjectMemberManagement.Update)]
    [HttpPut("project/members")]
    public Task<Response<int>> SaveMemberAsync(SaveProjectMemberCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Removes a member.
    /// </summary>
    [Auth(PermissionCatalog.ProjectManagement.Update, PermissionCatalog.ProjectMemberManagement.Update)]
    [HttpDelete("project/members")]
    public Task<Response<int>> RemoveMemberAsync([FromQuery] RemoveProjectMemberCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// The project roles that can be given to members.
    /// </summary>
    [Auth(PermissionCatalog.ProjectManagement.Update, PermissionCatalog.ProjectMemberManagement.Update)]
    [HttpGet("roles")]
    public Task<Response<List<ProjectRoleOptionDto>>> GetRoleOptionsAsync(CancellationToken cancellation) => _mediator.Send(new GetProjectRoleOptionsQuery(), cancellation);

    /// <summary>
    /// Users to add as members, by part of their name.
    /// </summary>
    [Auth(PermissionCatalog.ProjectManagement.Update, PermissionCatalog.ProjectMemberManagement.Update)]
    [HttpGet("project/members/candidates")]
    public Task<Response<List<ProjectUserOptionDto>>> GetUserOptionsAsync([FromQuery] GetProjectUserOptionsQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// What moving jobs and workflows to another project takes, and what stops it. Changes nothing.
    /// </summary>
    [Auth(PermissionCatalog.ProjectManagement.Move)]
    [HttpPost("move/plan")]
    public Task<Response<ProjectMovePlanDto>> PlanMoveAsync(PlanProjectMoveQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Moves jobs and workflows to another project with their history. Refused, with the reasons, when anything would be left pointing at nothing.
    /// </summary>
    [Auth(PermissionCatalog.ProjectManagement.Move)]
    [HttpPost("move")]
    public Task<Response<ProjectMovePlanDto>> MoveAsync(MoveProjectResourcesCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Turns projects on or off at runtime. Super admins only; refused while the configuration sets it.
    /// </summary>
    [Auth(PermissionCatalog.App.SuperAdmin)]
    [HttpPut("feature")]
    public Task<Response<bool>> SetEnabledAsync(SetProjectsEnabledCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
