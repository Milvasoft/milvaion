using Microsoft.Extensions.AI;
using Fulow.Application.Features.Ai.WorkflowTools;
using Fulow.Application.Interfaces.Ai;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.Reflection;
using System.Text.Json;

namespace Fulow.Api.Services;

/// <summary>
/// Runs the MCP tools in process, in the scope of the current request: the permission guard and the project context see the
/// signed-in user and that request's project.
/// </summary>
public class AssistantTools(IEnumerable<McpServerTool> serverTools, IServiceProvider services, WorkflowToolCatalog workflowTools, ILogger<AssistantTools> logger) : IAssistantTools
{
    // Name, method and read-only flag come from the tool classes of this assembly alone.
    private static readonly Dictionary<string, (Type Type, MethodInfo Method, bool IsReadOnly)> _methods =
        typeof(AssistantTools).Assembly.GetTypes()
                              .Where(t => t.GetCustomAttribute<McpServerToolTypeAttribute>() != null)
                              .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).Select(m => (Type: t, Method: m, Attribute: m.GetCustomAttribute<McpServerToolAttribute>())))
                              .Where(m => m.Attribute != null)
                              .ToDictionary(m => m.Attribute.Name, m => (m.Type, m.Method, m.Attribute.ReadOnly), StringComparer.Ordinal);

    /// <inheritdoc/>
    public IReadOnlyList<AssistantTool> Tools { get; } =
    [
        .. serverTools.Where(t => _methods.ContainsKey(t.ProtocolTool.Name))
                      .Select(t => new AssistantTool(t.ProtocolTool.Name, t.ProtocolTool.Description, t.ProtocolTool.InputSchema.GetRawText(), _methods[t.ProtocolTool.Name].IsReadOnly, t.ProtocolTool.Annotations?.DestructiveHint == true))
                      .OrderBy(t => t.Name, StringComparer.Ordinal)
    ];

    /// <inheritdoc/>
    public async Task<IReadOnlyList<AssistantTool>> ListAsync(CancellationToken cancellationToken = default) => [.. Tools, .. await workflowTools.ListAsync(cancellationToken)];

    /// <inheritdoc/>
    public async Task<AssistantToolResult> InvokeAsync(string name, string arguments, CancellationToken cancellationToken = default)
    {
        // What the tools change is written to the audit log as done by the assistant, for the signed-in user.
        using var actor = Fulow.Application.Audit.AuditActorScope.Enter(Fulow.Application.Features.Ai.Agent.AgentIdentity.Current != null ? Fulow.Domain.Enums.AuditActorType.Agent : Fulow.Domain.Enums.AuditActorType.Assistant);

        if (!_methods.TryGetValue(name, out var tool))
            return name.StartsWith(WorkflowToolCatalog.Prefix, StringComparison.Ordinal) ? await workflowTools.CallAsync(name, arguments, cancellationToken) : new AssistantToolResult("There is no such tool.", true);

        try
        {
            var function = AIFunctionFactory.Create(tool.Method,
                                                    _ => ActivatorUtilities.CreateInstance(services, tool.Type),
                                                    new AIFunctionFactoryOptions { Name = name, SerializerOptions = McpJsonUtilities.DefaultOptions });

            var values = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(arguments);
            var result = await function.InvokeAsync(new AIFunctionArguments(values.ToDictionary(v => v.Key, v => (object)v.Value)) { Services = services }, cancellationToken);

            return new AssistantToolResult(result is JsonElement element ? element.GetRawText() : JsonSerializer.Serialize(result, McpJsonUtilities.DefaultOptions), false);
        }
        catch (McpException ex)
        {
            // Written for the caller: what is missing or not found.
            return new AssistantToolResult(ex.Message, true);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException)
        {
            return new AssistantToolResult($"The arguments do not fit the tool: {ex.Message}", true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "The assistant's tool {Tool} failed", name);

            return new AssistantToolResult("The tool failed. The server log has the details.", true);
        }
    }
}
