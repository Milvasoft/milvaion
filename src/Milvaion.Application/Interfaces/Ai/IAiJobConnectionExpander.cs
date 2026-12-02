using Milvaion.Application.Interfaces.Secrets;

namespace Milvaion.Application.Interfaces.Ai;

/// <summary>
/// Adds the settings of the AI connection a job names to the job data that goes to the worker.
/// </summary>
/// <remarks>
/// The result holds a reference to the key, not the key: secret resolution at dispatch fills it in. It must never be
/// written back to the database, the cache, the logs or an API response.
/// </remarks>
public interface IAiJobConnectionExpander
{
    /// <summary>
    /// Returns the job data with the connection's settings added. Returns the job data unchanged when the job names no
    /// connection.
    /// </summary>
    /// <exception cref="AiConnectionException">The connection is disabled.</exception>
    Task<string> ExpandAsync(ScheduledJob job, CancellationToken cancellationToken = default);
}

/// <summary>
/// An AI connection a job names cannot be used. The occurrence fails and no message is published, as for a missing secret.
/// </summary>
public class AiConnectionException(string message) : SecretResolutionException(message);
