using Milvaion.Application.Connectors;

namespace Milvaion.Application.Interfaces;

/// <summary>
/// Turns the job data of a connector job into the request its worker makes.
/// </summary>
/// <remarks>
/// The result holds references to secrets, not secrets. It must never be written back to the database, the cache, the
/// logs or an API response.
/// </remarks>
public interface IConnectorJobExpander
{
    /// <summary>
    /// The request of the job, or null when it is not a connector job.
    /// </summary>
    /// <exception cref="ConnectorException">The connection or action cannot be used, or the input is not valid.</exception>
    Task<ConnectorJobRequest> ExpandAsync(ScheduledJob job, Guid occurrenceId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Job data for the worker, and the project its secrets belong to.
/// </summary>
/// <param name="JobData">The job data.</param>
/// <param name="ProjectId">Project of the occurrence. The job object of a workflow step does not carry it.</param>
public sealed record ConnectorJobRequest(string JobData, int ProjectId);
