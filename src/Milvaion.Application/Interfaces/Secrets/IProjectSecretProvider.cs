namespace Milvaion.Application.Interfaces.Secrets;

/// <summary>
/// A secret provider that keeps secrets per project. The resolver asks it with the project of the job; without
/// a project (<see cref="ISecretProvider.GetSecretAsync"/>) it finds nothing.
/// </summary>
public interface IProjectSecretProvider : ISecretProvider
{
    /// <summary>
    /// Reads one secret of a project.
    /// </summary>
    /// <param name="name">The secret name as written in the reference, without the provider prefix.</param>
    /// <param name="projectId">Project that owns the job.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The value, or <c>null</c> when the project has no secret with that name.</returns>
    Task<string> GetSecretAsync(string name, int projectId, CancellationToken cancellationToken = default);
}
