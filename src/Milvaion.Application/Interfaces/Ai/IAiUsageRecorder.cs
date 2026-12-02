namespace Milvaion.Application.Interfaces.Ai;

/// <summary>
/// Stores what AI calls used.
/// </summary>
public interface IAiUsageRecorder
{
    /// <summary>
    /// Stores one call the API made.
    /// </summary>
    Task RecordAsync(AiUsage usage, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the calls behind the results of AI jobs. A result that was already stored is skipped, and one that is not an AI
    /// result is ignored.
    /// </summary>
    /// <param name="resultsByOccurrence">Result text by occurrence id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task RecordWorkerResultsAsync(IReadOnlyDictionary<Guid, string> resultsByOccurrence, CancellationToken cancellationToken = default);
}
