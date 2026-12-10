using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Features.GitSync;
using Milvaion.Application.GitSync;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Git sync of the current project: its jobs, workflows and exclusion calendars kept as JSON files in a branch.
/// </summary>
/// <remarks>
/// <para>A push writes <c>jobs/</c>, <c>workflows/</c> and <c>calendars/</c> under the folder and commits them. A pull
/// is planned first (<c>plan</c>, changes nothing) and then applied with the commit of the plan, so what was reviewed is
/// what gets applied.</para>
/// <para>The credential is a project secret (an access token or a private SSH key); only its name is stored here.</para>
/// </remarks>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class GitSyncController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// The connection and the status of the last operation; null data when the project is not connected.
    /// </summary>
    [Auth(PermissionCatalog.GitSyncManagement.List)]
    [HttpGet("connection")]
    public Task<Response<GitSyncConnectionDto>> GetConnectionAsync(CancellationToken cancellation) => _mediator.Send(new GetGitSyncConnectionQuery(), cancellation);

    /// <summary>
    /// Connects the project to a repository, or changes the connection.
    /// </summary>
    [Auth(PermissionCatalog.GitSyncManagement.Update)]
    [HttpPut("connection")]
    public Task<Response<GitSyncConnectionDto>> SaveConnectionAsync(SaveGitSyncConnectionCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Disconnects the project. The repository stays as it is.
    /// </summary>
    [Auth(PermissionCatalog.GitSyncManagement.Update)]
    [HttpDelete("connection")]
    public Task<Response<bool>> DeleteConnectionAsync(CancellationToken cancellation) => _mediator.Send(new DeleteGitSyncConnectionCommand(), cancellation);

    /// <summary>
    /// Plans a pull: what would be created, updated and deleted, and what conflicts.
    /// </summary>
    [Auth(PermissionCatalog.GitSyncManagement.Pull)]
    [HttpPost("pull/plan")]
    public Task<Response<GitSyncPlan>> PlanPullAsync(CancellationToken cancellation) => _mediator.Send(new PlanGitPullCommand(), cancellation);

    /// <summary>
    /// Applies a pull.
    /// </summary>
    [Auth(PermissionCatalog.GitSyncManagement.Pull)]
    [HttpPost("pull")]
    public Task<Response<GitPullResult>> PullAsync(ApplyGitPullCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Commits the project's state to the branch and pushes it.
    /// </summary>
    [Auth(PermissionCatalog.GitSyncManagement.Push)]
    [HttpPost("push")]
    public Task<Response<GitPushResult>> PushAsync(PushToGitCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
