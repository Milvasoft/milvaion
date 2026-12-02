using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Dtos.AiEvalDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Ai.Evals;

/// <summary>
/// Lists the datasets of the current project.
/// </summary>
public record GetAiEvalDatasetListQuery : IQuery<List<AiEvalDatasetListDto>>;

/// <summary>
/// Handles the dataset list.
/// </summary>
public class GetAiEvalDatasetListQueryHandler(IMilvaionDbContextAccessor dbContextAccessor) : IInterceptable, IQueryHandler<GetAiEvalDatasetListQuery, List<AiEvalDatasetListDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<AiEvalDatasetListDto>>> Handle(GetAiEvalDatasetListQuery request, CancellationToken cancellationToken)
    {
        var db = dbContextAccessor.GetDbContext();
        // Without the cases and metrics, which can be large.
        var datasets = await db.Set<AiEvalDataset>().OrderBy(d => d.Name).Take(200).Select(d => new { d.Id, d.Name, d.Description, d.CaseCount, d.MetricCount }).ToListAsync(cancellationToken);
        var lastRuns = await db.Set<AiEvalRun>().GroupBy(r => r.DatasetId).Select(g => new { g.Key, At = g.Max(r => r.CreatedAt) }).ToDictionaryAsync(g => g.Key, g => g.At, cancellationToken);

        return Response<List<AiEvalDatasetListDto>>.Success([.. datasets.Select(d => new AiEvalDatasetListDto
        {
            Id = d.Id,
            Name = d.Name,
            Description = d.Description,
            CaseCount = d.CaseCount,
            MetricCount = d.MetricCount,
            LastRunAt = lastRuns.TryGetValue(d.Id, out var at) ? at : null
        })]);
    }
}

/// <summary>
/// Reads a dataset.
/// </summary>
public record GetAiEvalDatasetQuery : IQuery<AiEvalDatasetDto>
{
    /// <summary>Id of the dataset.</summary>
    public Guid DatasetId { get; set; }
}

/// <summary>
/// Handles the dataset.
/// </summary>
public class GetAiEvalDatasetQueryHandler(IMilvaionDbContextAccessor dbContextAccessor) : IInterceptable, IQueryHandler<GetAiEvalDatasetQuery, AiEvalDatasetDto>
{
    /// <inheritdoc/>
    public async Task<Response<AiEvalDatasetDto>> Handle(GetAiEvalDatasetQuery request, CancellationToken cancellationToken)
    {
        var dataset = await dbContextAccessor.GetDbContext().Set<AiEvalDataset>().AsNoTracking().FirstOrDefaultAsync(d => d.Id == request.DatasetId, cancellationToken);

        return dataset is null
            ? Response<AiEvalDatasetDto>.Error(default, "Dataset not found.")
            : Response<AiEvalDatasetDto>.Success(new AiEvalDatasetDto { Id = dataset.Id, Name = dataset.Name, Description = dataset.Description, Cases = dataset.Cases, Metrics = dataset.Metrics });
    }
}

/// <summary>
/// Lists the latest runs of a dataset.
/// </summary>
public record GetAiEvalRunListQuery : IQuery<List<AiEvalRunListDto>>
{
    /// <summary>The dataset.</summary>
    public Guid DatasetId { get; set; }
}

/// <summary>
/// Handles the run list.
/// </summary>
public class GetAiEvalRunListQueryHandler(IMilvaionDbContextAccessor dbContextAccessor) : IInterceptable, IQueryHandler<GetAiEvalRunListQuery, List<AiEvalRunListDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<AiEvalRunListDto>>> Handle(GetAiEvalRunListQuery request, CancellationToken cancellationToken)
    {
        var db = dbContextAccessor.GetDbContext();
        var runs = await db.Set<AiEvalRun>().Where(r => r.DatasetId == request.DatasetId).OrderByDescending(r => r.CreatedAt).Take(50).Select(r => new { r.Id, r.Name, r.Status, r.CreatedAt, r.CreatedBy, r.Total }).ToListAsync(cancellationToken);
        var ids = runs.Select(r => r.Id).ToList();
        var done = await db.Set<AiEvalResult>().Where(r => ids.Contains(r.RunId)).GroupBy(r => r.RunId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);

        return Response<List<AiEvalRunListDto>>.Success([.. runs.Select(r => new AiEvalRunListDto
        {
            Id = r.Id,
            Name = r.Name,
            Status = r.Status,
            CreatedAt = r.CreatedAt,
            CreatedBy = r.CreatedBy,
            Total = r.Total,
            Done = done.GetValueOrDefault(r.Id)
        })]);
    }
}

/// <summary>
/// Reads a run with its comparison.
/// </summary>
public record GetAiEvalRunQuery : IQuery<AiEvalRunDto>
{
    /// <summary>Id of the run.</summary>
    public Guid RunId { get; set; }
}

/// <summary>
/// Handles the run.
/// </summary>
public class GetAiEvalRunQueryHandler(IMilvaionDbContextAccessor dbContextAccessor) : IInterceptable, IQueryHandler<GetAiEvalRunQuery, AiEvalRunDto>
{
    /// <inheritdoc/>
    public async Task<Response<AiEvalRunDto>> Handle(GetAiEvalRunQuery request, CancellationToken cancellationToken)
    {
        var db = dbContextAccessor.GetDbContext();
        var run = await db.Set<AiEvalRun>().AsNoTracking().FirstOrDefaultAsync(r => r.Id == request.RunId, cancellationToken);

        if (run is null)
            return Response<AiEvalRunDto>.Error(default, "Run not found.");

        var results = await db.Set<AiEvalResult>().AsNoTracking().Where(r => r.RunId == run.Id).OrderBy(r => r.CaseIndex).ThenBy(r => r.VariantIndex).ToListAsync(cancellationToken);
        var connectionIds = run.Variants.Select(v => v.ConnectionId).ToList();
        var names = await db.Set<AiConnection>().Where(c => connectionIds.Contains(c.Id)).ToDictionaryAsync(c => c.Id, c => c.Name, cancellationToken);

        return Response<AiEvalRunDto>.Success(new AiEvalRunDto
        {
            Id = run.Id,
            DatasetId = run.DatasetId,
            Name = run.Name,
            Status = run.Status,
            Error = run.Error,
            CreatedAt = run.CreatedAt,
            FinishedAt = run.FinishedAt,
            Cases = run.Cases,
            Metrics = run.Metrics,
            Variants = [.. run.Variants.Select((v, i) => Summarize(v, names.GetValueOrDefault(v.ConnectionId), run.Metrics, [.. results.Where(r => r.VariantIndex == i)]))],
            Results = [.. results.Select(r => new AiEvalResultDto
            {
                VariantIndex = r.VariantIndex,
                CaseIndex = r.CaseIndex,
                Output = r.Output,
                Error = r.Error,
                Passed = r.Passed,
                Scores = r.Scores,
                Model = r.Model,
                InputTokens = r.InputTokens,
                OutputTokens = r.OutputTokens,
                Cost = r.Cost,
                DurationMs = r.DurationMs
            })]
        });
    }

    private static AiEvalVariantSummaryDto Summarize(AiEvalVariant variant, string connectionName, List<AiEvalMetric> metrics, List<AiEvalResult> results)
    {
        var answered = results.Where(r => r.Error == null).ToList();

        return new AiEvalVariantSummaryDto
        {
            Variant = variant,
            ConnectionName = connectionName,
            Done = results.Count,
            Passed = results.Count(r => r.Passed),
            Errors = results.Count - answered.Count,
            MetricPassRates = [.. metrics.Select((_, m) => answered.Count == 0 ? (double?)null : answered.Count(r => r.Scores.ElementAtOrDefault(m)?.Passed == true) / (double)answered.Count)],
            AverageRatings = [.. metrics.Select((_, m) => answered.Average(r => r.Scores.ElementAtOrDefault(m)?.Rating))],
            Cost = answered.Any(r => r.Cost != null) ? answered.Sum(r => r.Cost) : null,
            UnknownCostCalls = answered.Count(r => r.Cost == null),
            AverageDurationMs = answered.Count == 0 ? null : answered.Average(r => r.DurationMs)
        };
    }
}
