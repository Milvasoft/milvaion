using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Dtos.AiEvalDtos;
using Milvaion.Application.Features.Ai.Evals;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// AI evaluation endpoints.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class AiEvalsController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Lists the datasets of the current project.
    /// </summary>
    [Auth(PermissionCatalog.AiEvalManagement.List)]
    [HttpGet("datasets")]
    public Task<Response<List<AiEvalDatasetListDto>>> GetAiEvalDatasetsAsync(CancellationToken cancellation) => _mediator.Send(new GetAiEvalDatasetListQuery(), cancellation);

    /// <summary>
    /// Reads a dataset.
    /// </summary>
    [Auth(PermissionCatalog.AiEvalManagement.List)]
    [HttpGet("datasets/dataset")]
    public Task<Response<AiEvalDatasetDto>> GetAiEvalDatasetAsync([FromQuery] GetAiEvalDatasetQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Creates a dataset in the current project.
    /// </summary>
    [Auth(PermissionCatalog.AiEvalManagement.Create)]
    [HttpPost("datasets/dataset")]
    public Task<Response<Guid>> AddAiEvalDatasetAsync(CreateAiEvalDatasetCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Replaces a dataset. Runs keep the cases and metrics they were started with.
    /// </summary>
    [Auth(PermissionCatalog.AiEvalManagement.Update)]
    [HttpPut("datasets/dataset")]
    public Task<Response<Guid>> UpdateAiEvalDatasetAsync(UpdateAiEvalDatasetCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes a dataset with its runs.
    /// </summary>
    [Auth(PermissionCatalog.AiEvalManagement.Delete)]
    [HttpDelete("datasets/dataset")]
    public Task<Response<Guid>> RemoveAiEvalDatasetAsync([FromQuery] DeleteAiEvalDatasetCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Lists the latest runs of a dataset.
    /// </summary>
    [Auth(PermissionCatalog.AiEvalManagement.List)]
    [HttpGet("runs")]
    public Task<Response<List<AiEvalRunListDto>>> GetAiEvalRunsAsync([FromQuery] GetAiEvalRunListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Reads a run with its comparison.
    /// </summary>
    [Auth(PermissionCatalog.AiEvalManagement.List)]
    [HttpGet("runs/run")]
    public Task<Response<AiEvalRunDto>> GetAiEvalRunAsync([FromQuery] GetAiEvalRunQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Starts a run. Its calls go to AI connections of the project and count against its budgets.
    /// </summary>
    [Auth(PermissionCatalog.AiEvalManagement.Run)]
    [HttpPost("runs/run")]
    public Task<Response<Guid>> StartAiEvalRunAsync(StartAiEvalRunCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Cancels a run. Answers it has stay.
    /// </summary>
    [Auth(PermissionCatalog.AiEvalManagement.Run)]
    [HttpPost("runs/run/cancel")]
    public Task<Response<Guid>> CancelAiEvalRunAsync(CancelAiEvalRunCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes a run with its answers.
    /// </summary>
    [Auth(PermissionCatalog.AiEvalManagement.Delete)]
    [HttpDelete("runs/run")]
    public Task<Response<Guid>> RemoveAiEvalRunAsync([FromQuery] DeleteAiEvalRunCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
