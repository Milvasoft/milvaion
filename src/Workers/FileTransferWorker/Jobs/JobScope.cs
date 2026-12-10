using FileTransferWorker.Options;
using FileTransferWorker.Services;
using FileTransferWorker.Services.Endpoints;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;

namespace FileTransferWorker.Jobs;

/// <summary>
/// What every job of this worker starts with: its data, its workspace and the endpoints it opened.
/// </summary>
public sealed class JobScope<TData> : IAsyncDisposable where TData : WorkspaceJobData
{
    private readonly List<IFileEndpoint> _endpoints = [];

    private JobScope(IJobContext context, TData data, FileTransferWorkerOptions options, string workspaceId, LocalFileEndpoint workspace)
    {
        Context = context;
        Data = data;
        Options = options;
        WorkspaceId = workspaceId;
        Workspace = workspace;
    }

    /// <summary>Job context.</summary>
    public IJobContext Context { get; }

    /// <summary>Job data.</summary>
    public TData Data { get; }

    /// <summary>Worker options.</summary>
    public FileTransferWorkerOptions Options { get; }

    /// <summary>Workspace id, as given or the occurrence id.</summary>
    public string WorkspaceId { get; }

    /// <summary>The workspace.</summary>
    public LocalFileEndpoint Workspace { get; }

    /// <summary>Cancellation of the job.</summary>
    public CancellationToken CancellationToken => Context.CancellationToken;

    /// <summary>
    /// Reads the job data and opens the workspace.
    /// </summary>
    public static async Task<JobScope<TData>> OpenAsync(IJobContext context, FileTransferWorkerOptions options)
    {
        var data = context.GetData<TData>() ?? throw new PermanentJobException($"{typeof(TData).Name} is required but was null");

        var deleted = WorkspaceManager.CleanupExpired(options);

        if (deleted > 0)
            context.LogInformation($"Removed {deleted} workspace(s) unused for {options.WorkspaceRetentionHours} h");

        var workspaceId = WorkspaceManager.GetWorkspaceId(data.WorkspaceId, context.OccurrenceId);
        var folder = WorkspaceManager.Open(options, context.Job?.ProjectId ?? 0, workspaceId);
        var workspace = new LocalFileEndpoint(folder);

        await workspace.ConnectAsync(context.CancellationToken);

        context.LogInformation($"Workspace '{workspaceId}'");

        return new JobScope<TData>(context, data, options, workspaceId, workspace);
    }

    /// <summary>
    /// Opens an endpoint of the job data; null settings mean the workspace. The endpoint is closed with the scope.
    /// </summary>
    public async Task<IFileEndpoint> OpenEndpointAsync(EndpointSettings settings)
    {
        var target = EndpointResolver.Resolve(settings, Options);

        if (target.Protocol == FileProtocol.Local)
            return Workspace;

        var endpoint = await FileOperations.OpenAsync(target, Workspace.RootDirectory, Options, Context);

        _endpoints.Add(endpoint);

        return endpoint;
    }

    /// <summary>
    /// A new result for this job.
    /// </summary>
    public FileJobResult NewResult(IFileEndpoint location) => new() { WorkspaceId = WorkspaceId, Location = location.Location };

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        foreach (var endpoint in _endpoints)
            await endpoint.DisposeAsync();
    }
}
