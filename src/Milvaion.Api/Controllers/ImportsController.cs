using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Features.Imports;
using Milvaion.Application.Importing;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Imports jobs and workflows from other schedulers and workflow tools: n8n, Kestra, crontab, Kubernetes CronJob,
/// Hangfire, Quartz.NET and Temporal schedules. Imported files are read, never run, and credentials in them become
/// secret references.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class ImportsController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// The plan of an import: every item as converted, needs attention or unsupported, with what to finish, and the
    /// secrets to create. Changes nothing.
    /// </summary>
    [Auth(PermissionCatalog.ImportManagement.Plan)]
    [HttpPost("plan")]
    [RequestSizeLimit(8 * 1024 * 1024)]
    public Task<Response<ImportPlan>> PlanAsync(PlanImportCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Plans the import again and creates the selected items in the current project, in one transaction. Items an
    /// earlier import created are updated or left as they are. Also needs the permissions to create jobs and workflows.
    /// </summary>
    [Auth(PermissionCatalog.ImportManagement.Apply)]
    [HttpPost("apply")]
    [RequestSizeLimit(8 * 1024 * 1024)]
    public Task<Response<ImportReport>> ApplyAsync(ApplyImportCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// The files the import generates, as a zip in base64: C# job stubs for Hangfire, Quartz.NET and Temporal jobs, and
    /// the Command and SQL worker configuration the imported jobs need.
    /// </summary>
    [Auth(PermissionCatalog.ImportManagement.Plan)]
    [HttpPost("files")]
    [RequestSizeLimit(8 * 1024 * 1024)]
    public Task<Response<ImportFilesDto>> FilesAsync(GetImportFilesCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// What earlier imports created in the current project.
    /// </summary>
    [Auth(PermissionCatalog.ImportManagement.List)]
    [HttpGet("items")]
    public Task<Response<List<ImportedItemDto>>> ItemsAsync([FromQuery] GetImportedItemsQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
