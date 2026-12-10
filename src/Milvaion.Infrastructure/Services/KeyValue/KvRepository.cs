using Microsoft.EntityFrameworkCore;
using Milvaion.Application.KeyValue;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using Npgsql;

namespace Milvaion.Infrastructure.Services.KeyValue;

/// <summary>
/// Key/value store rows in PostgreSQL. Replace and delete are single conditional statements
/// (<c>UPDATE … WHERE "Id" = @id AND "Version" = @expected</c>), so the version check and the write are atomic.
/// </summary>
public sealed class KvRepository(MilvaionDbContext dbContext) : IKvRepository
{
    private readonly MilvaionDbContext _dbContext = dbContext;

    private IQueryable<KvEntry> Entries => _dbContext.KvEntries.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking();

    /// <inheritdoc/>
    public Task<KvEntry> FindAsync(int projectId, string ns, string key, CancellationToken cancellationToken = default)
        => Entries.FirstOrDefaultAsync(e => e.ProjectId == projectId && e.Namespace == ns && e.Key == key, cancellationToken);

    /// <inheritdoc/>
    public async Task<bool> TryInsertAsync(KvEntry entry, CancellationToken cancellationToken = default)
    {
        _dbContext.KvEntries.Add(entry);

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);

            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return false;
        }
        finally
        {
            _dbContext.Entry(entry).State = EntityState.Detached;
        }
    }

    /// <inheritdoc/>
    public async Task<bool> TryReplaceAsync(KvEntry entry, long expectedVersion, CancellationToken cancellationToken = default)
    {
        var changed = await _dbContext.KvEntries.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                      .Where(e => e.Id == entry.Id && e.Version == expectedVersion)
                                      .ExecuteUpdateAsync(s => s.SetProperty(e => e.Value, entry.Value)
                                                                .SetProperty(e => e.ValueType, entry.ValueType)
                                                                .SetProperty(e => e.Size, entry.Size)
                                                                .SetProperty(e => e.ExpiresAt, entry.ExpiresAt)
                                                                .SetProperty(e => e.Version, entry.Version)
                                                                .SetProperty(e => e.UpdatedBy, entry.UpdatedBy)
                                                                .SetProperty(e => e.CreationDate, entry.CreationDate)
                                                                .SetProperty(e => e.CreatorUserName, entry.CreatorUserName)
                                                                .SetProperty(e => e.LastModificationDate, entry.LastModificationDate)
                                                                .SetProperty(e => e.LastModifierUserName, entry.LastModifierUserName), cancellationToken);

        return changed == 1;
    }

    /// <inheritdoc/>
    public async Task<bool> TryDeleteAsync(Guid id, long expectedVersion, CancellationToken cancellationToken = default)
        => await _dbContext.KvEntries.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                     .Where(e => e.Id == id && e.Version == expectedVersion)
                                     .ExecuteDeleteAsync(cancellationToken) == 1;

    /// <inheritdoc/>
    public async Task<Dictionary<string, string>> GetValuesAsync(int projectId, IReadOnlyCollection<(string Namespace, string Key)> keys, DateTime now, CancellationToken cancellationToken = default)
    {
        if (keys.Count == 0)
            return [];

        var names = keys.Select(k => k.Key).Distinct().ToList();
        var spaces = keys.Select(k => k.Namespace).Distinct().ToList();
        var wanted = keys.Select(k => $"{k.Namespace}/{k.Key}").ToHashSet(StringComparer.Ordinal);

        var rows = await Entries.Where(e => e.ProjectId == projectId && spaces.Contains(e.Namespace) && names.Contains(e.Key) && (e.ExpiresAt == null || e.ExpiresAt > now))
                                .Select(e => new { e.Namespace, e.Key, e.Value })
                                .ToListAsync(cancellationToken);

        return rows.Where(r => wanted.Contains($"{r.Namespace}/{r.Key}")).ToDictionary(r => $"{r.Namespace}/{r.Key}", r => r.Value, StringComparer.Ordinal);
    }

    /// <inheritdoc/>
    public async Task<int> DeleteExpiredAsync(DateTime now, int batchSize, CancellationToken cancellationToken = default)
    {
        var ids = Entries.Where(e => e.ExpiresAt != null && e.ExpiresAt <= now).OrderBy(e => e.ExpiresAt).Select(e => e.Id).Take(batchSize);

        return await _dbContext.KvEntries.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).Where(e => ids.Contains(e.Id)).ExecuteDeleteAsync(cancellationToken);
    }
}
