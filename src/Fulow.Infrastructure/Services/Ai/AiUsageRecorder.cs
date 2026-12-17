using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Fulow.Ai;
using Fulow.Application.Features.Ai.Usage;
using Fulow.Application.Interfaces.Ai;
using Fulow.Domain;
using Fulow.Infrastructure.Persistence.Context;
using Milvasoft.Core.Abstractions;
using Milvasoft.Fulow.Sdk.Utils;
using Npgsql;
using System.Text.Json;

namespace Fulow.Infrastructure.Services.Ai;

/// <inheritdoc cref="IAiUsageRecorder"/>
public class AiUsageRecorder(IServiceScopeFactory scopeFactory, IAiBudgetGuard budgetGuard, ILoggerFactory loggerFactory) : IAiUsageRecorder
{
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<AiUsageRecorder>();
    private static readonly JsonSerializerOptions _jsonOptions = new() { PropertyNameCaseInsensitive = true };

    /// <inheritdoc/>
    public async Task RecordAsync(AiUsage usage, CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

        dbContext.AiUsages.Add(Sanitize(usage));

        await dbContext.SaveChangesAsync(cancellationToken);

        await AlertAsync(usage.ProjectId, usage.WorkflowId, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task RecordWorkerResultsAsync(IReadOnlyDictionary<Guid, string> resultsByOccurrence, CancellationToken cancellationToken = default)
    {
        var results = resultsByOccurrence.Select(r => (OccurrenceId: r.Key, Result: ParseResult(r.Value))).Where(r => r.Result != null).ToList();

        if (results.Count == 0)
            return;

        await using var scope = scopeFactory.CreateAsyncScope();

        var dbContext = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

        var occurrenceIds = results.Select(r => r.OccurrenceId).ToList();
        var keys = results.Select(r => DedupeKey(r.OccurrenceId, r.Result)).ToList();

        // Results are processed outside any request; every row carries the project of its occurrence.
        var occurrences = await dbContext.JobOccurrences
                                         .IgnoreQueryFilters([FulowDbContext.ProjectFilterName])
                                         .AsNoTracking()
                                         .Where(o => occurrenceIds.Contains(o.Id) && o.JobName == AiJobConnection.JobName)
                                         .Select(o => new { o.Id, o.ProjectId, o.WorkflowRunId, o.WorkflowStepId, WorkflowId = (Guid?)o.WorkflowRun.WorkflowId })
                                         .ToDictionaryAsync(o => o.Id, cancellationToken);

        var projectIds = occurrences.Values.Select(o => o.ProjectId).Distinct().ToList();
        var names = results.Where(r => r.Result.Connection != null).Select(r => r.Result.Connection.ToLowerInvariant()).Distinct().ToList();

        var connections = await dbContext.AiConnections
                                         .IgnoreQueryFilters([FulowDbContext.ProjectFilterName])
                                         .AsNoTracking()
                                         .Where(c => projectIds.Contains(c.ProjectId) && names.Contains(c.Name))
                                         .ToListAsync(cancellationToken);

        var stored = await dbContext.AiUsages
                                    .IgnoreQueryFilters([FulowDbContext.ProjectFilterName])
                                    .Where(u => keys.Contains(u.DedupeKey))
                                    .Select(u => u.DedupeKey)
                                    .ToListAsync(cancellationToken);

        foreach (var (occurrenceId, result) in results)
        {
            var key = DedupeKey(occurrenceId, result);

            if (stored.Contains(key) || !occurrences.TryGetValue(occurrenceId, out var occurrence))
                continue;

            var connection = result.Connection == null
                ? null
                : connections.FirstOrDefault(c => c.ProjectId == occurrence.ProjectId && string.Equals(c.Name, result.Connection, StringComparison.OrdinalIgnoreCase));

            dbContext.ChangeTracker.Clear();
            dbContext.AiUsages.Add(Sanitize(new AiUsage
            {
                Id = Guid.CreateVersion7(),
                ProjectId = occurrence.ProjectId,
                CreatedAt = DateTime.UtcNow,
                Source = AiUsageSource.Worker,
                Operation = AiJobConnection.JobName,
                ConnectionId = connection?.Id,
                ConnectionName = Limit(connection?.Name ?? result.Connection ?? result.ConfigName, 100),
                Provider = Limit(result.Provider, 50),
                Model = Limit(result.Model, 200),
                InputTokens = result.InputTokens,
                OutputTokens = result.OutputTokens,
                InputPricePerMillion = connection?.InputPricePerMillion,
                OutputPricePerMillion = connection?.OutputPricePerMillion,
                Cost = AiCost.Calculate(result.InputTokens, result.OutputTokens, connection?.InputPricePerMillion, connection?.OutputPricePerMillion),
                OccurrenceId = occurrenceId,
                WorkflowId = occurrence.WorkflowId,
                WorkflowRunId = occurrence.WorkflowRunId,
                WorkflowStepId = occurrence.WorkflowStepId,
                DedupeKey = key
            }));

            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
            {
                // Another API instance stored the same delivery.
                continue;
            }

            await AlertAsync(occurrence.ProjectId, occurrence.WorkflowId, cancellationToken);
        }
    }

    private async Task AlertAsync(int projectId, Guid? workflowId, CancellationToken cancellationToken)
    {
        try
        {
            await budgetGuard.AlertReachedAsync(projectId, workflowId, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The usage is stored; the next call checks the budgets again.
            _logger.Warning(ex, "AI budgets of project {ProjectId} could not be checked for an alert", projectId);
        }
    }

    /// <summary>
    /// The usage part of an AI job's result, or null when the text is not one. The text comes from a worker, so nothing in it
    /// is taken for granted.
    /// </summary>
    internal static WorkerResult ParseResult(string result)
    {
        if (string.IsNullOrWhiteSpace(result) || !result.TrimStart().StartsWith('{'))
            return null;

        try
        {
            var parsed = JsonSerializer.Deserialize<WorkerResult>(result, _jsonOptions);

            if (string.IsNullOrWhiteSpace(parsed?.Provider) || parsed.InputTokens < 0 || parsed.OutputTokens < 0)
                return null;

            return parsed with { Connection = string.IsNullOrWhiteSpace(parsed.Connection) ? null : parsed.Connection.Trim() };
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The same delivery gives the same key; a rerun of the occurrence, which is another call, gives another one.
    /// </summary>
    internal static string DedupeKey(Guid occurrenceId, WorkerResult result) => $"{occurrenceId:N}:{result.DurationMs}:{result.InputTokens}:{result.OutputTokens}";

    internal static string Limit(string text, int length) => text?.Length > length ? text[..length] : text;

    /// <summary>
    /// Makes a record storable and its numbers believable. A row that cannot be stored would not count against any budget.
    /// </summary>
    internal static AiUsage Sanitize(AiUsage usage)
    {
        usage.InputTokens = AiCost.Plausible(usage.InputTokens);
        usage.OutputTokens = AiCost.Plausible(usage.OutputTokens);
        usage.CacheReadTokens = AiCost.Plausible(usage.CacheReadTokens);
        usage.CacheWriteTokens = AiCost.Plausible(usage.CacheWriteTokens);
        usage.Cost = AiCost.Calculate(usage.InputTokens, usage.OutputTokens, usage.InputPricePerMillion, usage.OutputPricePerMillion, usage.CacheReadTokens, usage.CacheWriteTokens, usage.CacheReadPricePerMillion, usage.CacheWritePricePerMillion);
        usage.EstimatedCost = usage.Cost == null ? usage.EstimatedCost : null;
        usage.Model = Storable(usage.Model);
        usage.Provider = Storable(usage.Provider);
        usage.ConnectionName = Storable(usage.ConnectionName);
        usage.Operation = Storable(usage.Operation);
        usage.UserName = Storable(usage.UserName);

        return usage;
    }

    // Postgres text cannot hold the null character.
    private static string Storable(string text) => text?.Replace("\0", string.Empty, StringComparison.Ordinal);

    internal sealed record WorkerResult
    {
        public string Provider { get; init; }
        public string ConfigName { get; init; }
        public string Connection { get; init; }
        public string Model { get; init; }
        public long? InputTokens { get; init; }
        public long? OutputTokens { get; init; }
        public long? DurationMs { get; init; }
    }
}
