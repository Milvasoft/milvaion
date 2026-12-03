using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Milvaion.Api.Services;
using Milvaion.Application.Utils.Projects;
using System.Collections.Concurrent;
using System.Security.Claims;

namespace Milvaion.Api.Hubs;

/// <summary>
/// SignalR hub for real-time job updates to dashboard.
/// </summary>
[Authorize]
public class JobsHub(IMilvaionRepositoryBase<JobOccurrence> occurrenceRepository, IProjectContext projectContext, HubConnectionMonitor connectionMonitor, IMilvaionRepositoryBase<WorkflowRun> runRepository = null) : Hub
{
    private const string _projectIdItemKey = "ProjectId";

    private readonly IMilvaionRepositoryBase<JobOccurrence> _occurrenceRepository = occurrenceRepository;
    private readonly IProjectContext _projectContext = projectContext;
    private readonly HubConnectionMonitor _connectionMonitor = connectionMonitor;

    /// <summary>
    /// Route the hub is mapped to.
    /// </summary>
    public const string Route = "/hubs/jobs";

    /// <summary>
    /// Connections allowed to see the occurrence events of a project. List views listen to this group.
    /// </summary>
    public static string OccurrenceReadersGroup(int projectId) => $"occurrence_readers_{projectId}";

    // The list and detail permissions of every page that listens to this hub.
    private static readonly HashSet<string> _occurrenceReadPermissions =
    [
        PermissionCatalog.App.SuperAdmin,
        PermissionCatalog.ScheduledJobManagement.List,
        PermissionCatalog.ScheduledJobManagement.Detail,
        PermissionCatalog.WorkflowManagement.List,
        PermissionCatalog.WorkflowManagement.Detail
    ];

    // Track active groups and their members
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _activeGroups = new();

    /// <summary>
    /// Called when client connects.
    /// </summary>
    public override async Task OnConnectedAsync()
    {
        // The token of a directory user outlives the directory.
        if (!await _connectionMonitor.TryAddAsync(Context))
        {
            Context.Abort();
            return;
        }

        // The connection keeps the project it was opened in (the ?project= query parameter, or Default).
        Context.Items[_projectIdItemKey] = Context.GetHttpContext()?.Items[ProjectResolution.ItemKey] is ProjectResolution { Succeeded: true } resolution
            ? resolution.ProjectId
            : ProjectDefaults.DefaultProjectId;

        if (CanReadOccurrences())
            await Groups.AddToGroupAsync(Context.ConnectionId, OccurrenceReadersGroup((int)Context.Items[_projectIdItemKey]));

        if (CanReadWorkflows())
            await Groups.AddToGroupAsync(Context.ConnectionId, WorkflowRunsGroup((int)Context.Items[_projectIdItemKey]));

        await Clients.Caller.SendAsync("Connected", Context.ConnectionId);
        await base.OnConnectedAsync();
    }

    /// <summary>
    /// Subscribe to specific occurrence updates (for real-time log streaming).
    /// </summary>
    public async Task SubscribeToOccurrence(string occurrenceId)
    {
        if (!CanReadOccurrences())
            throw new HubException("Forbidden");

        // Without this check any reader could follow the logs of an occurrence it guessed or saw in a link,
        // including one of another project.
        if (!await IsOccurrenceInConnectionProjectAsync(occurrenceId))
            throw new HubException("Forbidden");

        var groupName = $"occurrence_{occurrenceId}";
        await Groups.AddToGroupAsync(Context.ConnectionId, groupName);

        // Track this group
        _activeGroups.GetOrAdd(groupName, _ => new ConcurrentDictionary<string, byte>())
                     .TryAdd(Context.ConnectionId, 0);
    }

    /// <summary>
    /// Subscribes to the changes of a workflow run (<c>WorkflowRunUpdated</c>). The runs of the connection's project are
    /// sent to every connection that may read workflows anyway; this is for a connection that wants one run only.
    /// </summary>
    public async Task SubscribeToWorkflowRun(string runId)
    {
        if (!CanReadWorkflows() || runRepository == null || !Guid.TryParse(runId, out var id))
            throw new HubException("Forbidden");

        var projectId = Context.Items.TryGetValue(_projectIdItemKey, out var value) && value is int connectionProjectId ? connectionProjectId : ProjectDefaults.DefaultProjectId;

        using (_projectContext.EnterSystemScope())
        {
            if (!await runRepository.AnyAsync(r => r.Id == id && r.ProjectId == projectId, cancellationToken: Context.ConnectionAborted))
                throw new HubException("Forbidden");
        }

        await Groups.AddToGroupAsync(Context.ConnectionId, WorkflowRunGroup(id));
    }

    /// <summary>
    /// Unsubscribes from the changes of a workflow run.
    /// </summary>
    public Task UnsubscribeFromWorkflowRun(string runId) => Guid.TryParse(runId, out var id) ? Groups.RemoveFromGroupAsync(Context.ConnectionId, WorkflowRunGroup(id)) : Task.CompletedTask;

    /// <summary>
    /// Group of the connections that see the workflow runs of a project.
    /// </summary>
    public static string WorkflowRunsGroup(int projectId) => $"workflow_runs_{projectId}";

    /// <summary>
    /// Group of the connections that follow one workflow run.
    /// </summary>
    public static string WorkflowRunGroup(Guid runId) => $"workflow_run_{runId}";

    /// <summary>
    /// Unsubscribe from specific occurrence updates.
    /// </summary>
    public async Task UnsubscribeFromOccurrence(string occurrenceId)
    {
        var groupName = $"occurrence_{occurrenceId}";
        await Groups.RemoveFromGroupAsync(Context.ConnectionId, groupName);

        // Remove from tracking
        if (_activeGroups.TryGetValue(groupName, out var members))
        {
            members.TryRemove(Context.ConnectionId, out _);

            // If group is empty, remove it from tracking
            if (members.IsEmpty)
                _activeGroups.TryRemove(groupName, out _);
        }
    }

    /// <summary>
    /// Called when a client disconnects.
    /// </summary>
    public override async Task OnDisconnectedAsync(Exception exception)
    {
        _connectionMonitor.Remove(Context.ConnectionId);

        // Remove this connection from all tracked groups
        foreach (var group in _activeGroups)
        {
            if (group.Value.TryRemove(Context.ConnectionId, out _))
            {
                await Groups.RemoveFromGroupAsync(Context.ConnectionId, group.Key);

                // If group is empty after removal, clean it up
                if (group.Value.IsEmpty)
                    _activeGroups.TryRemove(group.Key, out _);
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Server-side method to clean up occurrence group when job completes.
    /// Called from SignalRJobOccurrenceEventPublisher.
    /// </summary>
    public static void CleanupOccurrenceGroup(string occurrenceId)
    {
        var groupName = $"occurrence_{occurrenceId}";

        // Remove from tracking - SignalR group itself will be cleaned up by GC eventually
        // This prevents us from tracking millions of completed occurrences
        _activeGroups.TryRemove(groupName, out _);
    }

    /// <summary>
    /// Get count of active tracked groups (for monitoring).
    /// </summary>
    public static int GetActiveGroupCount() => _activeGroups.Count;

    private async Task<bool> IsOccurrenceInConnectionProjectAsync(string occurrenceId)
    {
        if (!Guid.TryParse(occurrenceId, out var id))
            return false;

        var projectId = Context.Items.TryGetValue(_projectIdItemKey, out var value) && value is int connectionProjectId ? connectionProjectId : ProjectDefaults.DefaultProjectId;

        // The project is matched explicitly, so the result does not depend on how this invocation's context resolves.
        using var systemScope = _projectContext.EnterSystemScope();

        return await _occurrenceRepository.AnyAsync(o => o.Id == id && o.ProjectId == projectId, cancellationToken: Context.ConnectionAborted);
    }

    private bool CanReadWorkflows() => Context.User?.FindAll(ClaimTypes.Role).Any(claim => _workflowReadPermissions.Contains(claim.Value)) ?? false;

    private static readonly HashSet<string> _workflowReadPermissions = [PermissionCatalog.App.SuperAdmin, PermissionCatalog.WorkflowManagement.List, PermissionCatalog.WorkflowManagement.Detail];

    private bool CanReadOccurrences() => Context.User?.FindAll(ClaimTypes.Role).Any(claim => _occurrenceReadPermissions.Contains(claim.Value)) ?? false;
}
