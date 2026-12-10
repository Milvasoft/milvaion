using MediatR;
using Milvaion.Application.Features.GitSync;
using Milvaion.Application.Features.KeyValue;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Api.Mcp;

/// <summary>
/// MCP tools covering the key/value store of the current project and its Git sync status.
/// </summary>
/// <remarks>
/// Like the other tools, every tool sends the same MediatR request the REST API uses.
/// </remarks>
[McpServerToolType]
public class MilvaionKvTools(IMediator mediator, McpPermissionGuard guard)
{
    private readonly IMediator _mediator = mediator;
    private readonly McpPermissionGuard _guard = guard;

    /// <summary>
    /// Lists entries of the key/value store.
    /// </summary>
    [McpServerTool(Name = "list_kv_entries", ReadOnly = true)]
    [Description("Lists entries of the project's key/value store - state that jobs (context.Kv) and workflows (KV nodes, kv('key')) keep between runs, such as watermarks and counters. Values are previewed; use get_kv_entry for a whole value.")]
    public async Task<object> ListKvEntriesAsync(
        [Description("Optional search over keys.")] string searchTerm = null,
        [Description("Optional namespace; all namespaces when empty.")] string @namespace = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.KvStoreManagement.List);

        var response = await _mediator.Send(new GetKvEntryListQuery { SearchTerm = searchTerm, Namespace = @namespace, PageNumber = 1, RowCount = 100 }, cancellationToken);

        return new { totalCount = response.TotalDataCount, entries = response.Data };
    }

    /// <summary>
    /// Gets one entry.
    /// </summary>
    [McpServerTool(Name = "get_kv_entry", ReadOnly = true)]
    [Description("Gets one entry of the key/value store with its whole JSON value, version and expiry.")]
    public async Task<object> GetKvEntryAsync(
        [Description("The key.")] string key,
        [Description("Namespace; 'default' when empty.")] string @namespace = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.KvStoreManagement.List);

        var response = await _mediator.Send(new GetKvEntryQuery { Key = key, Namespace = @namespace }, cancellationToken);

        return response.IsSuccess ? response.Data : throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? $"No key '{key}'.");
    }

    /// <summary>
    /// Sets a value.
    /// </summary>
    [McpServerTool(Name = "set_kv_entry", ReadOnly = false)]
    [Description("Sets a value in the key/value store. Jobs and workflows read it on their next run, so changing a watermark changes what they process: confirm with the user first.")]
    public async Task<object> SetKvEntryAsync(
        [Description("The key.")] string key,
        [Description("The value as JSON text, for example 42, \"text\" or {\"lastId\": 10}.")] string valueJson,
        [Description("Namespace; 'default' when empty.")] string @namespace = null,
        [Description("Seconds until it expires; never when empty.")] long? ttlSeconds = null,
        [Description("Write only while the entry is at this version (0: only while there is none).")] long? expectedVersion = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.KvStoreManagement.Update);

        JsonNode value;

        try
        {
            value = JsonNode.Parse(valueJson ?? "null");
        }
        catch (JsonException ex)
        {
            throw new McpException($"valueJson is not JSON: {ex.Message}");
        }

        var response = await _mediator.Send(new SetKvEntryCommand { Key = key, Namespace = @namespace, Value = value, TtlSeconds = ttlSeconds, ExpectedVersion = expectedVersion }, cancellationToken);

        return response.IsSuccess ? response.Data : throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "The value could not be set.");
    }

    /// <summary>
    /// Deletes a key.
    /// </summary>
    [McpServerTool(Name = "delete_kv_entry", ReadOnly = false, Destructive = true)]
    [Description("Deletes a key of the key/value store. Jobs and workflows that read it start from nothing: confirm with the user first.")]
    public async Task<object> DeleteKvEntryAsync(
        [Description("The key.")] string key,
        [Description("Namespace; 'default' when empty.")] string @namespace = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.KvStoreManagement.Delete);

        var response = await _mediator.Send(new DeleteKvEntryCommand { Key = key, Namespace = @namespace }, cancellationToken);

        return response.IsSuccess ? new { deleted = true, entry = response.Data } : throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "The key could not be deleted.");
    }

    /// <summary>
    /// The Git sync status.
    /// </summary>
    [McpServerTool(Name = "get_git_sync_status", ReadOnly = true)]
    [Description("Gets the Git sync connection of the project (repository, branch, folder, conflict policy, schedule) and the result of its last push, pull or plan. The credential is never returned.")]
    public async Task<object> GetGitSyncStatusAsync(CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.GitSyncManagement.List);

        var response = await _mediator.Send(new GetGitSyncConnectionQuery(), cancellationToken);

        return response.IsSuccess ? (object)response.Data ?? new { connected = false } : throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "The status could not be read.");
    }

    /// <summary>
    /// Plans a pull.
    /// </summary>
    [McpServerTool(Name = "plan_git_pull", ReadOnly = true)]
    [Description("Reads the connected Git branch and lists what a pull would create, update or delete, and which items conflict. Changes nothing; applying is done in the panel.")]
    public async Task<object> PlanGitPullAsync(CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.GitSyncManagement.Pull);

        var response = await _mediator.Send(new PlanGitPullCommand(), cancellationToken);

        return response.IsSuccess ? response.Data : throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "The plan could not be made.");
    }
}
