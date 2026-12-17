using Fulow.Application.Dtos.AiMemoryDtos;
using Fulow.Application.Features.Ai.Assistant;
using Fulow.Application.Interfaces.Ai;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.ComponentModel;

namespace Fulow.Api.Mcp;

/// <summary>
/// MCP tools for what an agent knows beyond the data: the product documentation and the memories of the assistant.
/// </summary>
/// <remarks>
/// Personal memories belong to the signed-in user; an api key reads and changes only those of the project, and those only
/// with AiAssistantManagement.ManageMemory.
/// </remarks>
[McpServerToolType]
public class FulowKnowledgeTools(IAssistantMemory memory, McpPermissionGuard guard)
{
    private const int _maxFound = 10;

    /// <summary>
    /// Searches the documentation.
    /// </summary>
    [McpServerTool(Name = "docs_search", ReadOnly = true)]
    [Description("Searches the Fulow documentation and returns the sections that match best, with their page and heading. Use it for how Fulow works and how to do something in it (settings, node types, workers, limits, deployment) before answering from memory; cite the page when it helps.")]
    public object DocsSearch([Description("Words for what you want to know, in English, for example \"retry policy workflow step\".")] string query)
        => AssistantDocs.Describe(AssistantDocs.Search(query));

    /// <summary>
    /// Reads a reference of the Fulow guide.
    /// </summary>
    [McpServerTool(Name = AssistantSkill.ReadGuideTool, ReadOnly = true)]
    [Description("Reads a part of the Fulow guide: \"tools\" (every tool by group and which ones change things), \"workflows\" (node types, ports, expressions, retries, a worked example), \"troubleshooting\" (failure patterns and what to check) or \"apps\" (the app definition). Read it before building a workflow or an app, or when a failure does not explain itself.")]
    public object ReadGuide([Description("tools, workflows, troubleshooting or apps.")] string topic)
        => AssistantSkill.Read(topic) ?? $"No such topic. Topics: {string.Join(", ", AssistantSkill.Topics)}.";

    /// <summary>
    /// Searches memories.
    /// </summary>
    [McpServerTool(Name = "memory_search", ReadOnly = true)]
    [Description("Searches what was remembered in earlier conversations: facts, decisions and preferences of this user and of the project, such as which jobs are critical or how the team names things. Search before asking the user something they may have said before.")]
    public async Task<object> MemorySearchAsync([Description("Words to look for.")] string query, CancellationToken cancellationToken = default)
    {
        guard.Require(PermissionCatalog.AiAssistantManagement.Use);

        var found = await memory.SearchAsync(guard.UserId, query, _maxFound, cancellationToken);

        return found.Count == 0 ? "Nothing remembered matches." : found.Select(m => new { m.Id, scope = m.ForProject ? "project" : "personal", m.Topic, m.Text, m.UpdatedAt });
    }

    /// <summary>
    /// Saves a personal memory.
    /// </summary>
    [McpServerTool(Name = "remember", ReadOnly = true)]
    [Description("Remembers one fact, decision or preference of this user for later conversations, such as \"answer in Turkish\" or \"job 'nightly-sync' may fail on Sundays, ignore it\". Save what the user asks you to remember and what they will want you to know next time; not what the tools can read again, and never secrets. Only this user sees it.")]
    public async Task<object> RememberAsync(
        [Description("One fact, at most 1000 characters, written so it makes sense without this conversation.")] string text,
        [Description("A few words it is about, such as a job name.")] string topic = null,
        CancellationToken cancellationToken = default)
    {
        guard.Require(PermissionCatalog.AiAssistantManagement.Use);

        if (guard.UserId is not { } userId)
            throw new McpException("Personal memories need a signed-in user. Use remember_for_project.");

        var (saved, error) = await memory.SaveAsync(userId, new AiMemoryRequest { Text = text, Topic = topic }, guard.CallerName, cancellationToken: cancellationToken);

        return saved ?? throw new McpException(error);
    }

    /// <summary>
    /// Deletes a personal memory.
    /// </summary>
    [McpServerTool(Name = "forget", ReadOnly = true)]
    [Description("Forgets one personal memory of this user, by the id memory_search gave. Use it when the user says something is no longer true.")]
    public async Task<object> ForgetAsync([Description("Id of the memory.")] Guid id, CancellationToken cancellationToken = default)
    {
        guard.Require(PermissionCatalog.AiAssistantManagement.Use);

        return guard.UserId is { } userId && await memory.ForgetAsync(userId, id, cancellationToken)
            ? new { forgotten = id }
            : throw new McpException("No personal memory has this id. A memory of the project is forgotten with forget_for_project.");
    }

    /// <summary>
    /// Saves a memory for the whole project.
    /// </summary>
    [McpServerTool(Name = "remember_for_project", ReadOnly = false)]
    [Description("Remembers one fact for everybody who uses the assistant in this project, such as an agreed naming rule or who owns a workflow. Everybody's assistant will read it, so save only what the user asks to share.")]
    public async Task<object> RememberForProjectAsync(
        [Description("One fact, at most 1000 characters, written so it makes sense without this conversation.")] string text,
        [Description("A few words it is about.")] string topic = null,
        CancellationToken cancellationToken = default)
    {
        guard.Require(PermissionCatalog.AiAssistantManagement.ManageMemory);

        var (saved, error) = await memory.SaveAsync(null, new AiMemoryRequest { Text = text, Topic = topic, ForProject = true }, guard.CallerName, cancellationToken: cancellationToken);

        return saved ?? throw new McpException(error);
    }

    /// <summary>
    /// Deletes a memory of the project.
    /// </summary>
    [McpServerTool(Name = "forget_for_project", ReadOnly = false, Destructive = true)]
    [Description("Forgets one memory of the project, for everybody, by the id memory_search gave.")]
    public async Task<object> ForgetForProjectAsync([Description("Id of the memory.")] Guid id, CancellationToken cancellationToken = default)
    {
        guard.Require(PermissionCatalog.AiAssistantManagement.ManageMemory);

        return await memory.ForgetAsync(null, id, cancellationToken) ? new { forgotten = id } : throw new McpException("No memory of the project has this id.");
    }
}
