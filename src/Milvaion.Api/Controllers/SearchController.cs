using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Features.Search;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// The global search of the dashboard's command palette.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class SearchController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Finds the records of the current project whose name contains the term: jobs, workflows, workers, triggers,
    /// AI connections, app connections and knowledge bases. Only the kinds the caller may list are searched.
    /// </summary>
    [HttpGet]
    public Task<Response<List<SearchHitDto>>> SearchAsync([FromQuery] GlobalSearchQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
