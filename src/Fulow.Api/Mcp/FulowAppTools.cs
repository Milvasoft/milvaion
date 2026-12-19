using MediatR;
using Fulow.Application.Features.Apps;
using Fulow.Domain;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fulow.Api.Mcp;

/// <summary>
/// MCP tools covering the apps of the current project: pages of forms, buttons, tables, charts, values and run lists
/// that run workflows and show their results, published at an address of their own.
/// </summary>
/// <remarks>
/// Like the other tools, every tool sends the same MediatR request the REST API uses. Apps use the permissions of
/// workflows, as an app is a page over workflows.
/// </remarks>
[McpServerToolType]
public class FulowAppTools(IMediator mediator, McpPermissionGuard guard)
{
    private const string _definitionHelp = "The page as JSON: {\"components\": [...]}, at most 100; \"fullPage\": true beside them opens the page without its name, frames and margins, and a single component fills the window. Each component has an id (a letter, then letters, digits, '_' or '-'), a type, x (column 0-11) and y (row from 0) where it starts, a width of 1 to 12 grid columns (x + width at most 12), a height of 1 to 30 rows of 40 pixels and autoHeight: true to grow with its content; components must not overlap. Without x and y they follow each other in order. Form, button, runs and code name either a workflowId or a jobId (a standalone job), not both. Types: text {text, variant: heading|body|note}; form {workflowId|jobId, label, confirm, waitForResult, timeoutSeconds, path} - the workflow's input form, or the text, number and yes/no keys of the job's data (an empty answer keeps the saved value); button {workflowId|jobId, label, confirm, input (fixed JSON object; for a job it goes over the saved data key by key), waitForResult, timeoutSeconds, path}; table {source, path, columns}; chart {source, path, chartType: bar|line|pie, xField, yFields}; kv {namespace, key, path}; runs {workflowId|jobId, limit 1-50}; code {code (HTML), workflowId|jobId, source, path, actions: [{name, workflowId|jobId, waitForResult, timeoutSeconds}]}. A source is {kind: lastRun, workflowId|jobId} (latest completed run's results), {kind: component, componentId} (the result of a form, button or code of the page) or {kind: kv, namespace, key}. Every component may have a title.";

    private readonly IMediator _mediator = mediator;
    private readonly McpPermissionGuard _guard = guard;

    /// <summary>
    /// Lists the apps.
    /// </summary>
    [McpServerTool(Name = "list_apps", ReadOnly = true)]
    [Description("Lists the apps of the project: pages of forms, buttons, tables and charts over workflows. Shows who may open each, whether it is published and how many components it has.")]
    public async Task<object> ListAppsAsync([Description("Optional search over names.")] string searchTerm = null, CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.List);

        var response = await _mediator.Send(new GetAppListQuery { SearchTerm = searchTerm, PageNumber = 1, RowCount = 200 }, cancellationToken);

        return new { totalCount = response.TotalDataCount, apps = response.Data };
    }

    /// <summary>
    /// Gets an app with its page.
    /// </summary>
    [McpServerTool(Name = "get_app", ReadOnly = true)]
    [Description("Gets an app with its whole page (components), access settings and audit fields. The address token is never returned; rotate_app_address makes a new one.")]
    public async Task<object> GetAppAsync([Description("The app's id.")] Guid appId, CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Detail);

        var response = await _mediator.Send(new GetAppQuery { AppId = appId }, cancellationToken);

        return response.IsSuccess && response.Data != null ? response.Data : throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "The app was not found.");
    }

    /// <summary>
    /// Creates an app.
    /// </summary>
    [McpServerTool(Name = "create_app", ReadOnly = false)]
    [Description("Creates an app. Answers its id and its address; the address is shown only this once, so pass it on to the user. " + _definitionHelp)]
    public async Task<object> CreateAppAsync(
        [Description("The name, at most 100 characters, unique in the project.")] string name,
        [Description(_definitionHelp)] string definitionJson = null,
        [Description("Shown under the name on the page.")] string description = null,
        [Description("Who may open it: Public (anyone with the address), SignedIn or Roles.")] AppAccess access = AppAccess.Public,
        [Description("Roles that may open it when access is Roles.")] List<string> roles = null,
        [Description("Sites that may embed it in a frame; any site when empty.")] List<string> allowedOrigins = null,
        [Description("Whether its address answers now.")] bool isPublished = false,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Create);

        var response = await _mediator.Send(new CreateAppCommand
        {
            Name = name,
            Description = description,
            Definition = ParseDefinition(definitionJson) ?? new JsonObject { ["components"] = new JsonArray() },
            Access = access,
            Roles = roles ?? [],
            AllowedOrigins = allowedOrigins ?? [],
            IsPublished = isPublished,
        }, cancellationToken);

        return response.IsSuccess ? response.Data : throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "The app could not be created.");
    }

    /// <summary>
    /// Changes an app.
    /// </summary>
    [McpServerTool(Name = "update_app", ReadOnly = false)]
    [Description("Changes an app. Only the arguments given change; the page is replaced whole when definitionJson is given. Visitors see the change at once when it is published. " + _definitionHelp)]
    public async Task<object> UpdateAppAsync(
        [Description("The app's id.")] Guid appId,
        [Description("A new name.")] string name = null,
        [Description(_definitionHelp)] string definitionJson = null,
        [Description("A new description; an empty text removes it.")] string description = null,
        [Description("Who may open it: Public, SignedIn or Roles.")] AppAccess? access = null,
        [Description("Roles that may open it when access is Roles.")] List<string> roles = null,
        [Description("Sites that may embed it in a frame; an empty list allows any site.")] List<string> allowedOrigins = null,
        [Description("Whether its address answers.")] bool? isPublished = null,
        CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Update);

        var current = await _mediator.Send(new GetAppQuery { AppId = appId }, cancellationToken);

        if (!current.IsSuccess || current.Data == null)
            throw new McpException(current.Messages?.FirstOrDefault()?.Message ?? "The app was not found.");

        var app = current.Data;

        var response = await _mediator.Send(new UpdateAppCommand
        {
            Id = appId,
            Name = name ?? app.Name,
            Description = description ?? app.Description,
            Definition = ParseDefinition(definitionJson) ?? app.Definition,
            Access = access ?? app.Access,
            Roles = roles ?? app.Roles,
            AllowedOrigins = allowedOrigins ?? app.AllowedOrigins,
            IsPublished = isPublished ?? app.IsPublished,
        }, cancellationToken);

        return response.IsSuccess ? new { updated = true, id = appId } : throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "The app could not be changed.");
    }

    /// <summary>
    /// Makes a new address.
    /// </summary>
    [McpServerTool(Name = "rotate_app_address", ReadOnly = false, Destructive = true)]
    [Description("Makes a new address for an app; the old one stops working at once, so people using it lose access. Confirm with the user first. Answers the new address, shown only this once.")]
    public async Task<object> RotateAppAddressAsync([Description("The app's id.")] Guid appId, CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Update);

        var response = await _mediator.Send(new RotateAppTokenCommand { AppId = appId }, cancellationToken);

        return response.IsSuccess ? response.Data : throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "The address could not be changed.");
    }

    /// <summary>
    /// Deletes an app.
    /// </summary>
    [McpServerTool(Name = "delete_app", ReadOnly = false, Destructive = true)]
    [Description("Deletes an app; its address stops working. The workflows it uses stay. Confirm with the user first.")]
    public async Task<object> DeleteAppAsync([Description("The app's id.")] Guid appId, CancellationToken cancellationToken = default)
    {
        _guard.Require(PermissionCatalog.WorkflowManagement.Delete);

        var response = await _mediator.Send(new DeleteAppCommand { AppId = appId }, cancellationToken);

        return response.IsSuccess ? new { deleted = true, id = appId } : throw new McpException(response.Messages?.FirstOrDefault()?.Message ?? "The app could not be deleted.");
    }

    private static JsonNode ParseDefinition(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;

        try
        {
            return JsonNode.Parse(json);
        }
        catch (JsonException ex)
        {
            throw new McpException($"definitionJson is not JSON: {ex.Message}");
        }
    }
}
