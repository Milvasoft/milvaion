using Milvaion.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Knowledge;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;

namespace Milvaion.Infrastructure.BackgroundServices;

/// <summary>
/// Makes the documents added to knowledge bases searchable: claims the pending ones, cuts them into chunks and embeds
/// them. A document whose processing failed for a passing reason (the provider was busy) is tried again later.
/// </summary>
public class KnowledgeIngestionService(IServiceProvider serviceProvider, ILoggerFactory loggerFactory) : BackgroundService
{
    /// <summary>How many times a passing failure is tried again.</summary>
    public const int MaxAttempts = 5;

    private const int _documentsAtOnce = 3;

    private static readonly TimeSpan _claimLength = TimeSpan.FromMinutes(15);

    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<KnowledgeIngestionService>();

    private DateTime _memoryCleanedAt = DateTime.MinValue;

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = 0;

            try
            {
                worked = await RunPassAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Error(ex, "Knowledge ingestion pass failed");
            }

            try
            {
                if (worked == 0)
                    await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Claims the documents that are due and processes them.
    /// </summary>
    /// <returns>How many it processed.</returns>
    public async Task<int> RunPassAsync(CancellationToken cancellationToken)
    {
        List<Guid> claimed;

        await using (var scope = serviceProvider.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();
            var now = DateTime.UtcNow;

            // What agents remember expires; once an hour is enough to keep the table small.
            if (now - _memoryCleanedAt > TimeSpan.FromHours(1))
            {
                _memoryCleanedAt = now;

                await dbContext.AgentMemoryMessages.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).Where(m => m.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);
            }
            var expires = now.Add(_claimLength);

            // Pending ones that are due, and ones whose processing stopped (the instance went away) once the claim ends.
            claimed = await dbContext.Database.SqlQuery<Guid>($"""
                UPDATE "KnowledgeDocuments" d SET "Status" = {(int)KnowledgeDocumentStatus.Processing}, "NextAttemptAt" = {expires}, "Attempts" = d."Attempts" + 1
                FROM (SELECT "Id" FROM "KnowledgeDocuments"
                      WHERE ("Status" = {(int)KnowledgeDocumentStatus.Pending} AND ("NextAttemptAt" IS NULL OR "NextAttemptAt" <= {now}))
                         OR ("Status" = {(int)KnowledgeDocumentStatus.Processing} AND "NextAttemptAt" < {now})
                      ORDER BY "CreationDate"
                      LIMIT {_documentsAtOnce}
                      FOR UPDATE SKIP LOCKED) due
                WHERE d."Id" = due."Id"
                RETURNING d."Id" AS "Value"
                """).ToListAsync(cancellationToken);
        }

        await Task.WhenAll(claimed.Select(id => ProcessAsync(id, cancellationToken)));

        return claimed.Count;
    }

    private async Task ProcessAsync(Guid documentId, CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();
        var documents = dbContext.KnowledgeDocuments.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]);

        string error;
        bool transient;

        try
        {
            var document = await documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken);

            if (document == null)
                return;

            (error, transient) = await scope.ServiceProvider.GetRequiredService<IKnowledgeService>()
                                            .ProcessDocumentAsync(documentId, new AiCallContext { Source = AiUsageSource.Knowledge, TimeoutSeconds = 120 }, cancellationToken);

            if (error == null)
                return;

            if (transient && document.Attempts < MaxAttempts)
            {
                var retryAt = DateTime.UtcNow.AddSeconds(Math.Min(600, 15 * Math.Pow(2, document.Attempts)));

                await documents.Where(d => d.Id == documentId)
                               .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, KnowledgeDocumentStatus.Pending)
                                                         .SetProperty(d => d.Error, Limit(error))
                                                         .SetProperty(d => d.NextAttemptAt, (DateTime?)retryAt), CancellationToken.None);

                _logger.Warning("Knowledge document {DocumentId} failed for now ({Error}); tried again at {RetryAt}", documentId, error, retryAt);

                return;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Taken again when the claim ends.
            return;
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Knowledge document {DocumentId} could not be processed", documentId);

            error = $"Processing failed: {ex.Message}";
        }

        await documents.Where(d => d.Id == documentId)
                       .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, KnowledgeDocumentStatus.Failed)
                                                 .SetProperty(d => d.Error, Limit(error))
                                                 .SetProperty(d => d.NextAttemptAt, (DateTime?)null), CancellationToken.None);
    }

    private static string Limit(string text) => text != null && text.Length > 2000 ? text[..2000] : text;
}
