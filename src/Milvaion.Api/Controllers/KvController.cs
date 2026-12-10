using Asp.Versioning;
using MediatR;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Dtos.KvDtos;
using Milvaion.Application.Features.KeyValue;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// The key/value store of the current project: state kept between runs, such as watermarks, the last processed id or
/// counters. Workers reach it with an API key (<c>context.Kv</c> in the SDK), workflows with KV nodes and <c>kv('key')</c>.
/// </summary>
/// <remarks>
/// A write that sends <c>expectedVersion</c> happens only while the entry is at that version (0: only while there is
/// none); otherwise the answer is an error whose message starts with <c>VersionConflict:</c> and whose data is the
/// current entry.
/// </remarks>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class KvController(IMediator mediator) : ControllerBase
{
    private readonly IMediator _mediator = mediator;

    /// <summary>
    /// Lists the entries of the current project, without expired ones.
    /// </summary>
    [Auth(PermissionCatalog.KvStoreManagement.List)]
    [HttpPatch]
    public Task<ListResponse<KvEntryListDto>> GetEntriesAsync(GetKvEntryListQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// The namespaces of the current project and how many keys each holds.
    /// </summary>
    [Auth(PermissionCatalog.KvStoreManagement.List)]
    [HttpGet("namespaces")]
    public Task<Response<List<KvNamespaceDto>>> GetNamespacesAsync(CancellationToken cancellation) => _mediator.Send(new GetKvNamespacesQuery(), cancellation);

    /// <summary>
    /// One entry with its value.
    /// </summary>
    [Auth(PermissionCatalog.KvStoreManagement.List)]
    [HttpGet("entry")]
    public Task<Response<KvEntryDto>> GetEntryAsync([FromQuery] GetKvEntryQuery request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Sets a value, optionally only at a version and with a time to live.
    /// </summary>
    [Auth(PermissionCatalog.KvStoreManagement.Update)]
    [HttpPut("entry")]
    public Task<Response<KvEntryDto>> SetEntryAsync(SetKvEntryCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Adds a number to a counter atomically.
    /// </summary>
    [Auth(PermissionCatalog.KvStoreManagement.Update)]
    [HttpPost("entry/increment")]
    public Task<Response<KvEntryDto>> IncrementEntryAsync(IncrementKvEntryCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);

    /// <summary>
    /// Deletes an entry, optionally only at a version.
    /// </summary>
    [Auth(PermissionCatalog.KvStoreManagement.Delete)]
    [HttpDelete("entry")]
    public Task<Response<KvEntryDto>> DeleteEntryAsync([FromQuery] DeleteKvEntryCommand request, CancellationToken cancellation) => _mediator.Send(request, cancellation);
}
