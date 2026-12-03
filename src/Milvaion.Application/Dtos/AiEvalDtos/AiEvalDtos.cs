namespace Milvaion.Application.Dtos.AiEvalDtos;

/// <summary>
/// A dataset in the list.
/// </summary>
public class AiEvalDatasetListDto
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>What it is for.</summary>
    public string Description { get; set; }

    /// <summary>Number of cases.</summary>
    public int CaseCount { get; set; }

    /// <summary>Number of metrics.</summary>
    public int MetricCount { get; set; }

    /// <summary>When it was last run (UTC).</summary>
    public DateTime? LastRunAt { get; set; }
}

/// <summary>
/// A dataset.
/// </summary>
public class AiEvalDatasetDto
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>What it is for.</summary>
    public string Description { get; set; }

    /// <summary>The cases.</summary>
    public List<AiEvalCase> Cases { get; set; }

    /// <summary>The metrics.</summary>
    public List<AiEvalMetric> Metrics { get; set; }
}

/// <summary>
/// A run in the list.
/// </summary>
public class AiEvalRunListDto
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>State.</summary>
    public AiEvalRunStatus Status { get; set; }

    /// <summary>When it was started (UTC).</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>Who started it.</summary>
    public string CreatedBy { get; set; }

    /// <summary>Answers it will have.</summary>
    public int Total { get; set; }

    /// <summary>Answers it has.</summary>
    public int Done { get; set; }
}

/// <summary>
/// A run with its comparison.
/// </summary>
public class AiEvalRunDto
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>The dataset.</summary>
    public Guid DatasetId { get; set; }

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>State.</summary>
    public AiEvalRunStatus Status { get; set; }

    /// <summary>Why it stopped early.</summary>
    public string Error { get; set; }

    /// <summary>When it was started (UTC).</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>When it ended (UTC).</summary>
    public DateTime? FinishedAt { get; set; }

    /// <summary>The cases it was started with.</summary>
    public List<AiEvalCase> Cases { get; set; }

    /// <summary>The metrics it was started with.</summary>
    public List<AiEvalMetric> Metrics { get; set; }

    /// <summary>What is compared, side by side.</summary>
    public List<AiEvalVariantSummaryDto> Variants { get; set; }

    /// <summary>The answers.</summary>
    public List<AiEvalResultDto> Results { get; set; }
}

/// <summary>
/// How a variant did.
/// </summary>
public class AiEvalVariantSummaryDto
{
    /// <summary>The variant.</summary>
    public AiEvalVariant Variant { get; set; }

    /// <summary>Name of its connection now; null when it was deleted.</summary>
    public string ConnectionName { get; set; }

    /// <summary>Answers it has.</summary>
    public int Done { get; set; }

    /// <summary>Answers that passed every metric.</summary>
    public int Passed { get; set; }

    /// <summary>Calls that failed.</summary>
    public int Errors { get; set; }

    /// <summary>Share of answers that passed, per metric, from 0 to 1. Null without answers.</summary>
    public List<double?> MetricPassRates { get; set; }

    /// <summary>Average rating per metric. Null for metrics that are not a judge.</summary>
    public List<double?> AverageRatings { get; set; }

    /// <summary>Cost of the answers whose cost is known, without the judges.</summary>
    public decimal? Cost { get; set; }

    /// <summary>Answers whose cost is unknown.</summary>
    public int UnknownCostCalls { get; set; }

    /// <summary>Average duration.</summary>
    public double? AverageDurationMs { get; set; }
}

/// <summary>
/// An answer.
/// </summary>
public class AiEvalResultDto
{
    /// <summary>Place of the variant.</summary>
    public int VariantIndex { get; set; }

    /// <summary>Place of the case.</summary>
    public int CaseIndex { get; set; }

    /// <summary>The answer.</summary>
    public string Output { get; set; }

    /// <summary>Why there is none.</summary>
    public string Error { get; set; }

    /// <summary>Whether every metric passed.</summary>
    public bool Passed { get; set; }

    /// <summary>One entry per metric.</summary>
    public List<AiEvalScore> Scores { get; set; }

    /// <summary>Model that answered.</summary>
    public string Model { get; set; }

    /// <summary>Input tokens.</summary>
    public long? InputTokens { get; set; }

    /// <summary>Output tokens.</summary>
    public long? OutputTokens { get; set; }

    /// <summary>Cost; null when unknown.</summary>
    public decimal? Cost { get; set; }

    /// <summary>Duration.</summary>
    public int DurationMs { get; set; }
}
