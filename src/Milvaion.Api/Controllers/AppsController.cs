using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Milvaion.Api.Services.Apps;
using Milvaion.Application.Features.Apps;
using Milvaion.Application.Utils.Attributes;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Components.Rest.MilvaResponse;
using System.Text.Json.Nodes;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Apps: pages built from components that start the project's workflows and show their results, published at
/// <c>/a/{token}</c>. An app only starts and reads workflows, so it needs the permissions of workflows.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class AppsController(IMediator mediator, AppRuntimeService runtime, MilvaionDbContext dbContext) : ControllerBase
{
    /// <summary>
    /// Lists the apps of the current project.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.List)]
    [HttpPatch]
    public Task<ListResponse<AppListDto>> GetAppsAsync(GetAppListQuery request, CancellationToken cancellation) => mediator.Send(request, cancellation);

    /// <summary>
    /// Gets an app with its page.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Detail)]
    [HttpGet("app")]
    public Task<Response<AppDto>> GetAppAsync([FromQuery] GetAppQuery request, CancellationToken cancellation) => mediator.Send(request, cancellation);

    /// <summary>
    /// Creates an app. Its address is answered once; only its hash is kept.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Create)]
    [HttpPost("app")]
    public Task<Response<AppTokenDto>> AddAppAsync(CreateAppCommand request, CancellationToken cancellation) => mediator.Send(request, cancellation);

    /// <summary>
    /// Replaces the page and the settings of an app.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Update)]
    [HttpPut("app")]
    public Task<Response<Guid>> UpdateAppAsync(UpdateAppCommand request, CancellationToken cancellation) => mediator.Send(request, cancellation);

    /// <summary>
    /// Makes a new address for an app; the old one stops answering.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Update)]
    [HttpPost("app/rotate")]
    public Task<Response<AppTokenDto>> RotateAppTokenAsync(RotateAppTokenCommand request, CancellationToken cancellation) => mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes an app.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Delete)]
    [HttpDelete("app")]
    public Task<Response<Guid>> DeleteAppAsync([FromQuery] DeleteAppCommand request, CancellationToken cancellation) => mediator.Send(request, cancellation);

    /// <summary>
    /// The saved page of an app as its address shows it, for the designer's preview. Works whether or not it is published.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Detail)]
    [HttpPost("app/preview/describe")]
    public async Task<IResult> PreviewDescribeAsync([FromQuery] Guid appId, CancellationToken cancellation)
    {
        var app = await FindAsync(appId, cancellation);

        return app == null ? NotFoundResult() : await runtime.DescribeAsync(app, cancellation);
    }

    /// <summary>
    /// Starts the run of a form or a button of an app, from the designer's preview: <c>{ componentId, input }</c>.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Trigger)]
    [HttpPost("app/preview/run")]
    public async Task<IResult> PreviewRunAsync([FromQuery] Guid appId, [FromBody] JsonObject body, CancellationToken cancellation)
    {
        var app = await FindAsync(appId, cancellation);

        return app == null ? NotFoundResult() : await runtime.RunAsync(app, body ?? [], cancellation);
    }

    /// <summary>
    /// The result of a run the preview started: <c>{ componentId }</c>.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Detail)]
    [HttpPost("app/preview/run/{runId:guid}")]
    public async Task<IResult> PreviewRunResultAsync([FromQuery] Guid appId, Guid runId, [FromBody] JsonObject body, CancellationToken cancellation)
    {
        var app = await FindAsync(appId, cancellation);

        return app == null ? NotFoundResult() : await runtime.RunResultAsync(app, runId, body ?? [], cancellation);
    }

    /// <summary>
    /// The data of a table, a chart, a key/value value or a run list, from the designer's preview: <c>{ componentId }</c>.
    /// </summary>
    [Auth(PermissionCatalog.WorkflowManagement.Detail)]
    [HttpPost("app/preview/data")]
    public async Task<IResult> PreviewDataAsync([FromQuery] Guid appId, [FromBody] JsonObject body, CancellationToken cancellation)
    {
        var app = await FindAsync(appId, cancellation);

        return app == null ? NotFoundResult() : await runtime.DataAsync(app, body ?? [], cancellation);
    }

    // The project query filter keeps it to the current project.
    private Task<MilvaionApp> FindAsync(Guid appId, CancellationToken cancellation) => dbContext.Apps.AsNoTracking().FirstOrDefaultAsync(a => a.Id == appId, cancellation);

    private static IResult NotFoundResult() => Results.Json(new { error = "App not found." }, statusCode: StatusCodes.Status404NotFound);
}
