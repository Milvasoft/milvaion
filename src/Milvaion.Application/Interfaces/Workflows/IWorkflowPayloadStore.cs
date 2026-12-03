namespace Milvaion.Application.Interfaces.Workflows;

/// <summary>
/// Keeps outputs of workflow steps that are too large for their step run. The reference names the store it is in, so a
/// store kept elsewhere (an object store) can be added next to the database one.
/// </summary>
public interface IWorkflowPayloadStore
{
    /// <summary>
    /// Outputs up to this size (UTF-8 bytes) stay in their step run.
    /// </summary>
    public const int InlineLimitBytes = 256 * 1024;

    /// <summary>
    /// Stores an output of a run, in the caller's transaction when there is one.
    /// </summary>
    /// <returns>Its reference.</returns>
    Task<string> SaveAsync(int projectId, Guid runId, string content, CancellationToken cancellationToken = default);

    /// <summary>
    /// The outputs of the references that exist and that the caller may read.
    /// </summary>
    Task<Dictionary<string, string>> LoadAsync(IEnumerable<string> references, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether an output is too large to stay in its step run.
    /// </summary>
    public static bool IsLarge(string content) => content != null && (content.Length > InlineLimitBytes / 3 && System.Text.Encoding.UTF8.GetByteCount(content) > InlineLimitBytes);
}
