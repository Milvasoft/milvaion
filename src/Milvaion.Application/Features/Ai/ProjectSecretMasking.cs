using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Interfaces.Secrets;

namespace Milvaion.Application.Features.Ai;

/// <summary>
/// Masks the secrets of a project in text that is about to leave it.
/// </summary>
public class ProjectSecretMasking(IMilvaionDbContextAccessor dbContextAccessor, ISecretResolver secretResolver, ISecretMasker secretMasker)
{
    /// <summary>
    /// Makes the masker know the secrets of the project and the ones <paramref name="text"/> refers to. The masker knows only
    /// values this instance resolved lately; reading them again covers whatever dispatched the job, and however long ago.
    /// </summary>
    public async Task LearnAsync(int projectId, string text, CancellationToken cancellationToken)
    {
        var names = await dbContextAccessor.GetDbContext().Set<ProjectSecret>().Where(s => s.ProjectId == projectId).Select(s => s.Name).ToListAsync(cancellationToken);

        foreach (var reference in names.Select(n => $"db:{n}").Concat(SecretReferences.Find(text)).Distinct())
        {
            try
            {
                await secretResolver.ResolveAsync(SecretReferences.Format(reference), projectId, cancellationToken);
            }
            catch (SecretResolutionException)
            {
                // Deleted or unreachable: its value is not known here. Values were also masked when the run reported them.
            }
        }
    }

    /// <summary>
    /// <paramref name="text"/> with known secret values replaced by their names.
    /// </summary>
    public string Mask(string text) => secretMasker.Mask(text);
}
