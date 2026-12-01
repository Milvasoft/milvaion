using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Infrastructure.Persistence.Context;

namespace Milvaion.Infrastructure.Services.Secrets;

/// <summary>
/// Reads the encrypted secrets that are managed on the dashboard's Secrets page. Secrets belong to a project:
/// a job sees only the secrets of its own project.
/// </summary>
public class DatabaseSecretProvider(IServiceScopeFactory scopeFactory, ISecretCipher cipher) : IProjectSecretProvider
{
    /// <summary>
    /// Provider name used in configuration and explicit references.
    /// </summary>
    public const string ProviderName = "db";

    /// <inheritdoc/>
    public string Name => ProviderName;

    /// <inheritdoc/>
    /// <remarks>Without a project there is nothing to look in.</remarks>
    public Task<string> GetSecretAsync(string name, CancellationToken cancellationToken = default) => Task.FromResult<string>(null);

    /// <inheritdoc/>
    public async Task<string> GetSecretAsync(string name, int projectId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var lowered = name.ToLowerInvariant();

        await using var scope = scopeFactory.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        // Dispatch runs outside any request; the project comes from the job, so the filter is replaced by an explicit condition.
        var secret = await dbContext.Secrets
                                    .IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                    .AsNoTracking()
                                    .Where(s => s.ProjectId == projectId && s.Name == lowered)
                                    .Select(s => new { s.EncryptedValue, s.KeyId })
                                    .FirstOrDefaultAsync(cancellationToken);

        if (secret == null)
            return null;

        return cipher.Decrypt(secret.EncryptedValue, secret.KeyId, ISecretCipher.ContextFor(projectId, lowered));
    }
}
