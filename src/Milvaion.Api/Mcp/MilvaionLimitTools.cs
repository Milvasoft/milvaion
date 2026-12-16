using MediatR;
using Milvaion.Application.Features.ExecutionLimits;
using Milvaion.Domain.Enums;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.ComponentModel;

namespace Milvaion.Api.Mcp;

/// <summary>
/// MCP tools covering the rate limits and concurrency groups of the current project.
/// </summary>
/// <remarks>
/// Like the other tools, every tool sends the same MediatR request the REST API uses.
/// </remarks>
[McpServerToolType]
public class MilvaionLimitTools(IMediator mediator, McpPermissionGuard guard)
{
    private readonly IMediator _mediator = mediator;
    private readonly McpPermissionGuard _guard = guard;

    /// <summary>
    /// Lists the limits.
    /// </summary>
    [McpServerTool(Name = "list_limits", ReadOnly = true)]
    [Description("Lists the rate limits (units per second, minute, hour or day, optionally per key) and the shared concurrency groups (active runs at once) of the project, with how many jobs and workflows use each.")]
    public async Task<object> ListLimitsAsync(CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.ExecutionLimitManagement.List);

        return Unwrap(await _mediator.Send(new GetExecutionLimitsQuery(), cancellationToken));
    }

    /// <summary>
    /// Live usage of the limits.
    /// </summary>
    [McpServerTool(Name = "get_limit_usage", ReadOnly = true)]
    [Description("Shows how many units each rate limit spent in its current window (with the busiest keys of per-key limits), and the active and waiting runs of each concurrency group. Use it to see why runs wait.")]
    public async Task<object> GetLimitUsageAsync(
        [Description("How many keys of a per-key limit to list; 10 when empty.")] int? topKeys = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.ExecutionLimitManagement.List);

        return Unwrap(await _mediator.Send(new GetExecutionLimitUsageQuery { TopKeys = topKeys }, cancellationToken));
    }

    /// <summary>
    /// Creates or changes a rate limit.
    /// </summary>
    [McpServerTool(Name = "save_rate_limit", ReadOnly = false)]
    [Description("Creates a rate limit, or changes the one whose id is given. Jobs name it in their rate limits; a lower limit makes their runs wait, so confirm with the user first.")]
    public async Task<object> SaveRateLimitAsync(
        [Description("Name: lower case letters, digits, '.', '_' or '-', for example erp-api.")] string name,
        [Description("Units one window allows.")] int limit,
        [Description("Window: Second, Minute, Hour or Day.")] RateLimitWindow window = RateLimitWindow.Minute,
        [Description("Whether each key value (for example a customer id) has its own budget.")] bool perKey = false,
        [Description("What the limit protects.")] string description = null,
        [Description("Id of the limit to change; empty to create one.")] Guid? id = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.ExecutionLimitManagement.Update);

        var response = await _mediator.Send(new SaveRateLimitCommand { Id = id, Name = name, Limit = limit, Window = window, PerKey = perKey, Description = description }, cancellationToken);

        return new { id = Unwrap(response) };
    }

    /// <summary>
    /// Deletes a rate limit.
    /// </summary>
    [McpServerTool(Name = "delete_rate_limit", ReadOnly = false, Destructive = true)]
    [Description("Deletes a rate limit. Jobs that still name it run without it. Confirm with the user first.")]
    public async Task<object> DeleteRateLimitAsync([Description("Id of the limit.")] Guid id, CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.ExecutionLimitManagement.Delete);

        return new { id = Unwrap(await _mediator.Send(new DeleteRateLimitCommand { Id = id }, cancellationToken)) };
    }

    /// <summary>
    /// Creates or changes a concurrency group.
    /// </summary>
    [McpServerTool(Name = "save_concurrency_group", ReadOnly = false)]
    [Description("Creates a shared concurrency group, or changes the one whose id is given. Jobs and workflows that name the group never have more active runs together than its limit; confirm with the user first.")]
    public async Task<object> SaveConcurrencyGroupAsync(
        [Description("Name: lower case letters, digits, '.', '_' or '-'.")] string name,
        [Description("Runs of the group that may be active at once.")] int maxRuns,
        [Description("What the group protects.")] string description = null,
        [Description("Id of the group to change; empty to create one.")] Guid? id = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.ExecutionLimitManagement.Update);

        return new { id = Unwrap(await _mediator.Send(new SaveConcurrencyLimitCommand { Id = id, Name = name, MaxRuns = maxRuns, Description = description }, cancellationToken)) };
    }

    /// <summary>
    /// Deletes a concurrency group.
    /// </summary>
    [McpServerTool(Name = "delete_concurrency_group", ReadOnly = false, Destructive = true)]
    [Description("Deletes a concurrency group. Jobs and workflows that still name it are limited by their own keys only. Confirm with the user first.")]
    public async Task<object> DeleteConcurrencyGroupAsync([Description("Id of the group.")] Guid id, CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.ExecutionLimitManagement.Delete);

        return new { id = Unwrap(await _mediator.Send(new DeleteConcurrencyLimitCommand { Id = id }, cancellationToken)) };
    }

    private static T Unwrap<T>(Milvasoft.Components.Rest.MilvaResponse.Response<T> response)
        => response.IsSuccess ? response.Data : throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "The request failed.");
}
