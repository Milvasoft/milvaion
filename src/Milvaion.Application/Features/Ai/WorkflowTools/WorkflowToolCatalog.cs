using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Features.Ai.Connections;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Interfaces.Ai;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Features.Ai.WorkflowTools;

/// <summary>
/// Whether a workflow is offered as a tool. The workflow engine decides it from the workflow; until then none is.
/// </summary>
public interface IWorkflowToolSwitch
{
    /// <summary>
    /// Whether <paramref name="workflow"/> is a tool.
    /// </summary>
    bool IsExposed(Workflow workflow);
}

/// <summary>
/// Offers no workflow as a tool.
/// </summary>
public sealed class NoWorkflowTools : IWorkflowToolSwitch
{
    /// <inheritdoc/>
    public bool IsExposed(Workflow workflow) => false;
}

/// <summary>
/// The workflows of the current project that are tools: for the MCP server and the assistant. Calling one starts a run with
/// the arguments as its input, as the caller and through the normal trigger, so its input schema, permission and project
/// apply.
/// </summary>
public partial class WorkflowToolCatalog(IMilvaionDbContextAccessor dbContextAccessor, IWorkflowToolSwitch toolSwitch, IMediator mediator, IHttpContextAccessor httpContextAccessor, IProjectContext projectContext)
{
    /// <summary>Start of the name of every workflow tool.</summary>
    public const string Prefix = "workflow_";

    private const int _maxTools = 100;
    private const string _anyInput = """{"type":"object"}""";

    private List<(AssistantTool Tool, Guid WorkflowId)> _tools;

    /// <summary>
    /// The tools. Never read-only: a run can do anything its steps do.
    /// </summary>
    public async Task<IReadOnlyList<AssistantTool>> ListAsync(CancellationToken cancellationToken = default) => [.. (await LoadAsync(cancellationToken)).Select(t => t.Tool)];

    /// <summary>
    /// Starts a run of the workflow behind <paramref name="name"/>.
    /// </summary>
    public async Task<AssistantToolResult> CallAsync(string name, string arguments, CancellationToken cancellationToken = default)
    {
        var workflowId = (await LoadAsync(cancellationToken)).Where(t => t.Tool.Name == name).Select(t => (Guid?)t.WorkflowId).FirstOrDefault();

        if (workflowId == null)
            return new AssistantToolResult("There is no such tool.", true);

        if (!httpContextAccessor.CallerHolds(PermissionCatalog.WorkflowManagement.Trigger))
            return new AssistantToolResult($"This credential does not have the '{PermissionCatalog.WorkflowManagement.Trigger}' permission.", true);

        JsonNode input;

        try
        {
            input = string.IsNullOrWhiteSpace(arguments) ? new JsonObject() : JsonNode.Parse(arguments, documentOptions: new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        catch (JsonException)
        {
            return new AssistantToolResult("The arguments are not JSON.", true);
        }

        var caller = httpContextAccessor.HttpContext?.User?.Identity?.Name ?? "unknown";

        var response = await mediator.Send(new TriggerWorkflowCommand { WorkflowId = workflowId.Value, Input = input, Reason = $"Called as the tool {name} by {caller}" }, cancellationToken);

        return response.IsSuccess
            ? new AssistantToolResult(JsonSerializer.Serialize(new { workflowRunId = response.Data?.Id, message = "The run was started. Read it with get_workflow_run." }), false)
            : new AssistantToolResult(string.Join(" ", response.Messages?.Select(m => m.Message) ?? ["The run could not be started."]), true);
    }

    /// <summary>
    /// The name of a workflow's tool: from its name, with the start of its id so that two names cannot collide.
    /// </summary>
    public static string NameOf(Workflow workflow)
    {
        var slug = NotNameCharacters().Replace(workflow.Name?.ToLowerInvariant() ?? string.Empty, "_").Trim('_');

        if (slug.Length > 40)
            slug = slug[..40].TrimEnd('_');

        return $"{Prefix}{(slug.Length == 0 ? string.Empty : slug + "_")}{workflow.Id.ToString("N")[^8..]}";
    }

    private async Task<List<(AssistantTool Tool, Guid WorkflowId)>> LoadAsync(CancellationToken cancellationToken)
    {
        if (_tools != null)
            return _tools;

        // Only in a request whose project is known, and only of that project: the filter alone is not enough where it is bypassed.
        if (projectContext?.Kind != ProjectScopeKind.Resolved)
            return _tools = [];

        var projectId = projectContext.ProjectId;
        var workflows = await dbContextAccessor.GetDbContext().Set<Workflow>().AsNoTracking().Where(w => w.IsActive && w.ProjectId == projectId).OrderBy(w => w.Name).ToListAsync(cancellationToken);

        return _tools = [.. workflows.Where(toolSwitch.IsExposed).Take(_maxTools).Select(w => (new AssistantTool(NameOf(w), Describe(w), Schema(w), IsReadOnly: false), w.Id))];
    }

    private static string Describe(Workflow workflow)
    {
        var text = new StringBuilder($"Starts a run of the workflow \"{workflow.Name}\" with the arguments as its input. It has real effects.");

        if (!string.IsNullOrWhiteSpace(workflow.Description))
            text.Append(' ').Append(workflow.Description.Length > 2_000 ? workflow.Description[..2_000] : workflow.Description);

        return text.ToString();
    }

    // The input schema of the published version; any object without one.
    private static string Schema(Workflow workflow) => workflow.Definition?.InputSchema is { } schema && schema["type"] is JsonValue type && type.TryGetValue<string>(out var name) && name == "object" ? schema.ToJsonString() : _anyInput;

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotNameCharacters();
}
