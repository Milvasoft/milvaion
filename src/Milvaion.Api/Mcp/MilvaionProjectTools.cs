using MediatR;
using Milvaion.Application.Features.Projects;
using Milvaion.Application.Interfaces;
using ModelContextProtocol.Server;
using System.ComponentModel;

namespace Milvaion.Api.Mcp;

/// <summary>
/// MCP tools that tell a client which project it works in and which others it could use. Every other tool works in the
/// project of the request: the one of the API key, or the one named by the <c>X-Milvaion-Project</c> header.
/// </summary>
[McpServerToolType]
public class MilvaionProjectTools(IMediator mediator, IProjectContext projectContext)
{
    private readonly IMediator _mediator = mediator;
    private readonly IProjectContext _projectContext = projectContext;

    /// <summary>
    /// The projects the caller can work in.
    /// </summary>
    [McpServerTool(Name = "list_projects", ReadOnly = true)]
    [Description("Lists the projects the caller can work in, with the caller's role and permissions in each, and which one this connection works in. Every other tool answers for the current project only. An MCP connection cannot switch project by itself: to work in another project, connect with an API key created in that project, or send the X-Milvaion-Project header with the project's slug (sign-in tokens only).")]
    public async Task<object> ListProjectsAsync(CancellationToken cancellationToken = default)
    {
        var response = await _mediator.Send(new GetMyProjectsQuery(), cancellationToken);
        var data = response.Data;

        return new
        {
            projectsEnabled = data?.Enabled ?? false,
            currentProject = data?.CurrentSlug,
            howToSwitch = "Reconnect with an API key of the other project, or with the header X-Milvaion-Project: <slug> on a sign-in token.",
            projects = (data?.Projects ?? []).Select(p => new
            {
                p.Slug,
                p.Name,
                p.IsDefault,
                p.IsArchived,
                p.Role,
                Current = p.Slug == data.CurrentSlug,
                PermissionCount = p.Permissions.Count
            })
        };
    }

    /// <summary>
    /// The project this connection works in.
    /// </summary>
    [McpServerTool(Name = "get_current_project", ReadOnly = true)]
    [Description("Returns the project this connection works in (slug and name). Every answer of the other tools is about this project only.")]
    public async Task<object> GetCurrentProjectAsync(CancellationToken cancellationToken = default)
    {
        var response = await _mediator.Send(new GetMyProjectsQuery(), cancellationToken);
        var current = response.Data?.Projects.FirstOrDefault(p => p.Slug == response.Data.CurrentSlug);

        return new
        {
            projectsEnabled = response.Data?.Enabled ?? false,
            slug = response.Data?.CurrentSlug,
            name = current?.Name,
            id = _projectContext.Kind == ProjectScopeKind.Resolved ? _projectContext.ProjectId : (int?)null,
            isArchived = current?.IsArchived ?? false,
            role = current?.Role
        };
    }
}
