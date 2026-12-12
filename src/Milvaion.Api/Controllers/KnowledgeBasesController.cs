using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Features.Knowledge;
using Milvaion.Application.Interfaces.Knowledge;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Knowledge base endpoints: documents that agents and workflows search by meaning.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class KnowledgeBasesController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Lists the knowledge bases of the current project with their document and chunk counts.
    /// </summary>
    [Auth(PermissionCatalog.KnowledgeBaseManagement.List)]
    [HttpPatch]
    public Task<ListResponse<KnowledgeBaseDto>> GetKnowledgeBasesAsync(GetKnowledgeBaseListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Creates a knowledge base.
    /// </summary>
    [Auth(PermissionCatalog.KnowledgeBaseManagement.Create)]
    [HttpPost("knowledgebase")]
    public Task<Response<Guid>> AddKnowledgeBaseAsync(CreateKnowledgeBaseCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Replaces the settings of a knowledge base. The embedding model is fixed while the base has documents.
    /// </summary>
    [Auth(PermissionCatalog.KnowledgeBaseManagement.Update)]
    [HttpPut("knowledgebase")]
    public Task<Response<Guid>> UpdateKnowledgeBaseAsync(UpdateKnowledgeBaseCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes a knowledge base with its documents.
    /// </summary>
    [Auth(PermissionCatalog.KnowledgeBaseManagement.Delete)]
    [HttpDelete("knowledgebase")]
    public Task<Response<Guid>> RemoveKnowledgeBaseAsync([FromQuery] DeleteKnowledgeBaseCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Lists the documents of a knowledge base, newest first.
    /// </summary>
    [Auth(PermissionCatalog.KnowledgeBaseManagement.List)]
    [HttpGet("documents")]
    public Task<Response<List<KnowledgeDocumentDto>>> GetDocumentsAsync([FromQuery] GetKnowledgeDocumentListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Adds a text or an uploaded file to a knowledge base. It is made searchable in the background.
    /// </summary>
    [Auth(PermissionCatalog.KnowledgeBaseManagement.Update)]
    [HttpPost("documents")]
    public Task<Response<Guid>> AddDocumentAsync(AddKnowledgeDocumentCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Removes a document from its knowledge base.
    /// </summary>
    [Auth(PermissionCatalog.KnowledgeBaseManagement.Update)]
    [HttpDelete("documents")]
    public Task<Response<Guid>> RemoveDocumentAsync([FromQuery] DeleteKnowledgeDocumentCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Searches a knowledge base by meaning. Calls the embedding model once.
    /// </summary>
    [Auth(PermissionCatalog.KnowledgeBaseManagement.List)]
    [HttpPost("search")]
    public Task<Response<List<KnowledgeSearchHit>>> SearchAsync(SearchKnowledgeBaseQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
