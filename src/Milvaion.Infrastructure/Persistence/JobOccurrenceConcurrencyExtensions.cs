using Milvasoft.BulkExtensions;
using Microsoft.EntityFrameworkCore;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using Npgsql;

namespace Milvaion.Infrastructure.Persistence;

/// <summary>
/// Concurrency control for the many writers of <see cref="JobOccurrence"/> rows.
/// </summary>
/// <remarks>
/// Milvasoft.BulkExtensions does not apply concurrency tokens, so a row version would not protect the bulk
/// updates these services use. Instead the rows are locked and re-checked in the transaction that writes
/// them, which turns read-then-write into a single atomic step.
/// </remarks>
public static class JobOccurrenceConcurrencyExtensions
{
    /// <summary>
    /// The state of an occurrence row as seen under its row lock.
    /// </summary>
    public sealed class LockedOccurrenceRow
    {
        /// <summary>Occurrence id.</summary>
        public Guid Id { get; set; }

        /// <summary>Status currently stored in the database.</summary>
        public JobOccurrenceStatus Status { get; set; }

        /// <summary>Project the occurrence belongs to.</summary>
        public int ProjectId { get; set; }

        /// <summary>Heartbeat currently stored in the database.</summary>
        public DateTime? LastHeartbeat { get; set; }

        /// <summary><see cref="JobOccurrence.StepAttempt"/> currently stored in the database.</summary>
        public int StepAttempt { get; set; }
    }

    /// <summary>
    /// Bulk-updates only the occurrences whose current database state still allows the write.
    /// Rows that no longer exist are skipped.
    /// </summary>
    /// <param name="dbContext">Context to write with.</param>
    /// <param name="occurrences">Candidates carrying the new values.</param>
    /// <param name="canWrite">Receives the candidate and its locked row; returns whether the write may proceed.</param>
    /// <param name="configure">Bulk configuration.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The candidates that were not written.</returns>
    public static async Task<List<JobOccurrence>> BulkUpdateGuardedAsync(this MilvaionDbContext dbContext,
                                                                         List<JobOccurrence> occurrences,
                                                                         Func<JobOccurrence, LockedOccurrenceRow, bool> canWrite,
                                                                         Action<BulkConfig> configure,
                                                                         CancellationToken cancellationToken)
    {
        if (occurrences.Count == 0)
            return [];

        // Part of the caller's transaction.
        if (dbContext.Database.CurrentTransaction != null)
            return await UpdateLockedRowsAsync(dbContext, occurrences, canWrite, configure, cancellationToken);

        return await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            var rejected = await UpdateLockedRowsAsync(dbContext, occurrences, canWrite, configure, ct);

            await transaction.CommitAsync(ct);

            return rejected;
        }, cancellationToken);
    }

    /// <summary>
    /// Locks the rows of the occurrences for the current transaction and returns their state. A consistent lock order
    /// prevents deadlocks between concurrent batches, so a transaction with several batches locks all of them here first.
    /// The lock is the one an update that keeps the key takes: it serializes the writers, but not the inserts of logs
    /// that refer to the occurrences, which would otherwise wait for it, and could deadlock with it, in their own order.
    /// </summary>
    public static Task<Dictionary<Guid, LockedOccurrenceRow>> LockOccurrencesAsync(this MilvaionDbContext dbContext, IEnumerable<Guid> occurrenceIds, CancellationToken cancellationToken)
        => dbContext.Database
                    .SqlQueryRaw<LockedOccurrenceRow>($"""SELECT "Id", "Status", "LastHeartbeat", "ProjectId", "StepRetryCount" + "StepRetryAfterCount" AS "StepAttempt" FROM "{TableNames.JobOccurrences}" WHERE "Id" = ANY(@ids) ORDER BY "Id" FOR NO KEY UPDATE""",
                                                      new NpgsqlParameter("ids", occurrenceIds.Distinct().ToArray()))
                    .ToDictionaryAsync(r => r.Id, cancellationToken);

    private static async Task<List<JobOccurrence>> UpdateLockedRowsAsync(MilvaionDbContext dbContext,
                                                                         List<JobOccurrence> occurrences,
                                                                         Func<JobOccurrence, LockedOccurrenceRow, bool> canWrite,
                                                                         Action<BulkConfig> configure,
                                                                         CancellationToken cancellationToken)
    {
        var ordered = occurrences.OrderBy(o => o.Id).ToList();
        var rows = await dbContext.LockOccurrencesAsync(ordered.Select(o => o.Id), cancellationToken);

        var toWrite = new List<JobOccurrence>(ordered.Count);
        var rejected = new List<JobOccurrence>();

        foreach (var occurrence in ordered)
        {
            if (rows.TryGetValue(occurrence.Id, out var row) && canWrite(occurrence, row))
            {
                // The bulk update writes ProjectId with the other columns. A candidate built in memory or from a
                // projection may not carry it; never write anything but the stored value.
                occurrence.ProjectId = row.ProjectId;
                toWrite.Add(occurrence);
            }
            else
                rejected.Add(occurrence);
        }

        if (toWrite.Count > 0)
            await dbContext.BulkUpdateAsync(toWrite, bc => RestrictToIncludedColumns(bc, configure), cancellationToken: cancellationToken);

        return rejected;
    }

    /// <summary>
    /// Applies <paramref name="configure"/> and makes sure the update writes only the columns it names.
    /// </summary>
    /// <remarks>
    /// Milvasoft.BulkExtensions' BulkUpdate honours <see cref="BulkConfig.PropertiesToInclude"/> only;
    /// <see cref="BulkConfig.PropertiesToIncludeOnUpdate"/> is for upserts. A configuration that names its columns in the
    /// latter alone would write every column, and the candidates here are often projections, so the columns they do not
    /// carry (WorkflowStepId, StepRetryCount, JobVersion...) would be overwritten with defaults.
    /// </remarks>
    public static void RestrictToIncludedColumns(BulkConfig config, Action<BulkConfig> configure)
    {
        configure?.Invoke(config);

        if (config.PropertiesToInclude is not { Count: > 0 } && config.PropertiesToIncludeOnUpdate is { Count: > 0 } onUpdate)
            config.PropertiesToInclude = [.. onUpdate];
    }
}
