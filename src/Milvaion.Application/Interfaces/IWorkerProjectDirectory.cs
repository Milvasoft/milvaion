namespace Milvaion.Application.Interfaces;

/// <summary>
/// Which project each worker serves.
/// </summary>
/// <remarks>
/// A worker that connects through the worker gateway serves the project of the API key it registered with, because the
/// gateway hands it the jobs of that project only. Every other worker (RabbitMQ, Kafka) takes its jobs from the broker,
/// which routes by worker and job name alone, so it serves every project.
/// </remarks>
public interface IWorkerProjectDirectory
{
    /// <summary>
    /// The project of every gateway worker, by worker id in lower case. Workers that are not in it serve every project.
    /// Registrations whose keys are all revoked do not count.
    /// </summary>
    Task<IReadOnlyDictionary<string, int>> GetGatewayProjectsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Forgets the cached registrations, after a worker registered through the gateway or a key was revoked.
    /// </summary>
    void Invalidate();
}

/// <summary>
/// Rules about which project a worker serves.
/// </summary>
public static class WorkerProjects
{
    /// <summary>
    /// The project a gateway worker serves, or null for a worker that serves every project.
    /// </summary>
    public static int? ProjectOf(IReadOnlyDictionary<string, int> gatewayProjects, string workerId)
        => workerId != null && gatewayProjects != null && gatewayProjects.TryGetValue(workerId.ToLowerInvariant(), out var projectId) ? projectId : null;

    /// <summary>
    /// True when the worker can run jobs of <paramref name="projectId"/>.
    /// </summary>
    public static bool Serves(IReadOnlyDictionary<string, int> gatewayProjects, string workerId, int projectId)
        => ProjectOf(gatewayProjects, workerId) is not { } bound || bound == projectId;
}
