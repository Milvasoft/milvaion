using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Audit;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;

namespace Milvaion.Infrastructure.Services.Audit;

/// <summary>
/// Seals and checks the tamper-evident chain of the audit log.
/// </summary>
/// <remarks>
/// One instance seals at a time, under a named lock, so the chain has one order. Rows are sealed in id order, but a row
/// whose insert committed late is simply sealed in a later pass: the chain index, not the id, is the order of the chain.
/// </remarks>
public sealed class AuditChainService(MilvaionDbContext dbContext, IProjectContext projectContext, ILockService lockService) : IAuditChainService
{
    private const string _lockName = "audit-chain-sealer";
    private const int _batchSize = 500;
    private const int _verifyBatchSize = 2000;
    private static readonly string _instanceId = $"{Environment.MachineName}:{Guid.NewGuid():N}";

    /// <inheritdoc/>
    public async Task<int> SealAsync(CancellationToken cancellationToken = default)
    {
        if (!await lockService.TryAcquireNamedLockAsync(_lockName, _instanceId, TimeSpan.FromMinutes(2), cancellationToken))
            return 0;

        try
        {
            using var system = projectContext.EnterSystemScope();

            var sealedRows = 0;

            while (!cancellationToken.IsCancellationRequested)
            {
                var last = await dbContext.ActivityLogs.IgnoreQueryFilters()
                                                      .AsNoTracking()
                                                      .Where(l => l.ChainIndex != null)
                                                      .OrderByDescending(l => l.ChainIndex)
                                                      .Select(l => new { l.ChainIndex, l.Hash })
                                                      .FirstOrDefaultAsync(cancellationToken);

                // Tracked (the context does not track by default), so the batch is written in one round trip.
                var rows = await dbContext.ActivityLogs.IgnoreQueryFilters()
                                                      .AsTracking()
                                                      .Where(l => l.ChainIndex == null)
                                                      .OrderBy(l => l.Id)
                                                      .Take(_batchSize)
                                                      .ToListAsync(cancellationToken);

                if (rows.Count == 0)
                    break;

                var previousIndex = last?.ChainIndex;
                var previousHash = last?.Hash;

                foreach (var row in rows)
                {
                    AuditChain.Seal(row, previousIndex, previousHash);

                    previousIndex = row.ChainIndex;
                    previousHash = row.Hash;
                }

                await dbContext.SaveChangesAsync(cancellationToken);

                dbContext.ChangeTracker.Clear();

                sealedRows += rows.Count;

                if (rows.Count < _batchSize)
                    break;
            }

            return sealedRows;
        }
        finally
        {
            await lockService.ReleaseNamedLockAsync(_lockName, _instanceId, CancellationToken.None);
        }
    }

    /// <inheritdoc/>
    public async Task<AuditChainReport> VerifyAsync(CancellationToken cancellationToken = default)
    {
        using var system = projectContext.EnterSystemScope();

        var unsealed = await dbContext.ActivityLogs.IgnoreQueryFilters().LongCountAsync(l => l.ChainIndex == null, cancellationToken);

        ActivityLog previous = null;
        long? first = null;
        long checkedRows = 0;
        long after = 0;

        while (true)
        {
            var rows = await dbContext.ActivityLogs.IgnoreQueryFilters()
                                                  .AsNoTracking()
                                                  .Where(l => l.ChainIndex != null && l.ChainIndex > after)
                                                  .OrderBy(l => l.ChainIndex)
                                                  .Take(_verifyBatchSize)
                                                  .ToListAsync(cancellationToken);

            foreach (var row in rows)
            {
                first ??= row.ChainIndex;

                var problem = AuditChain.Check(previous, row);

                if (problem is not null)
                {
                    return new AuditChainReport
                    {
                        Valid = false,
                        CheckedRows = checkedRows,
                        FirstChainIndex = first,
                        LastChainIndex = previous?.ChainIndex,
                        UnsealedRows = unsealed,
                        BrokenAtChainIndex = row.ChainIndex,
                        BrokenRowId = row.Id,
                        Problem = problem,
                        CheckedAt = DateTimeOffset.UtcNow
                    };
                }

                previous = row;
                checkedRows++;
            }

            if (rows.Count < _verifyBatchSize)
                break;

            after = rows[^1].ChainIndex!.Value;
        }

        return new AuditChainReport
        {
            Valid = true,
            CheckedRows = checkedRows,
            FirstChainIndex = first,
            LastChainIndex = previous?.ChainIndex,
            UnsealedRows = unsealed,
            CheckedAt = DateTimeOffset.UtcNow
        };
    }
}
