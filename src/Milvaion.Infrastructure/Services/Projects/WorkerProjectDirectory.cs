using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Interfaces;
using Milvaion.Infrastructure.Services.Postgres;
using Npgsql;

namespace Milvaion.Infrastructure.Services.Projects;

/// <summary>
/// Default <see cref="IWorkerProjectDirectory"/>: reads the gateway registrations, cached for a few seconds.
/// </summary>
public sealed class WorkerProjectDirectory(NpgsqlDataSource dataSource, IMemoryCache cache, ILogger<WorkerProjectDirectory> logger) : IWorkerProjectDirectory
{
    private const string _cacheKey = "milvaion:worker-gateway-projects";
    private static readonly TimeSpan _cacheLifetime = TimeSpan.FromSeconds(10);

    /// <inheritdoc/>
    public async Task<IReadOnlyDictionary<string, int>> GetGatewayProjectsAsync(CancellationToken cancellationToken = default)
    {
        if (cache.TryGetValue(_cacheKey, out IReadOnlyDictionary<string, int> cached))
            return cached;

        IReadOnlyDictionary<string, int> projects;

        try
        {
            // The newest registration with a key that still works decides; the gateway refuses to bind an id to a
            // second project while the first one has such a key.
            var rows = await dataSource.QueryAsync("""
                SELECT DISTINCT ON (r."WorkerId") r."WorkerId", r."ProjectId"
                FROM "WorkerGatewayRegistrations" r JOIN "MilvaionApiKeys" k ON k."Id" = r."ApiKeyId"
                WHERE k."RevokedAt" IS NULL AND k."IsDeleted" = false
                ORDER BY r."WorkerId", r."RegisteredAt" DESC
                """, reader => (WorkerId: reader.GetString(0), ProjectId: reader.GetInt32(1)), cancellationToken);

            projects = rows.ToDictionary(r => r.WorkerId.ToLowerInvariant(), r => r.ProjectId, StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException)
        {
            logger.LogWarning(ex, "The worker gateway registrations could not be read; every worker is treated as serving every project.");

            return new Dictionary<string, int>();
        }

        cache.Set(_cacheKey, projects, _cacheLifetime);

        return projects;
    }

    /// <inheritdoc/>
    public void Invalidate() => cache.Remove(_cacheKey);
}
