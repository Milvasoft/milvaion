using Microsoft.EntityFrameworkCore;
using Milvaion.Domain.Enums;
using Milvaion.Domain.JsonModels;
using Milvasoft.Core.EntityBases.Concrete;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// Cases to try prompts and models on, and how answers are judged.
/// </summary>
[Table(TableNames.AiEvalDatasets)]
public class AiEvalDataset : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// Name of the dataset.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>
    /// What it is for.
    /// </summary>
    [MaxLength(500)]
    public string Description { get; set; }

    /// <summary>
    /// The cases.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public List<AiEvalCase> Cases { get; set; } = [];

    /// <summary>
    /// How answers are judged.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public List<AiEvalMetric> Metrics { get; set; } = [];

    /// <summary>
    /// Number of cases, so that lists need not read them.
    /// </summary>
    public int CaseCount { get; set; }

    /// <summary>
    /// Number of metrics.
    /// </summary>
    public int MetricCount { get; set; }
}

/// <summary>
/// One comparison of prompts and models on a dataset. Keeps the cases and metrics it was started with.
/// </summary>
[Table(TableNames.AiEvalRuns)]
[Index(nameof(Status))]
[Index(nameof(DatasetId), nameof(CreatedAt))]
public class AiEvalRun : BaseEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// The dataset.
    /// </summary>
    public Guid DatasetId { get; set; }

    /// <summary>
    /// Name of the run.
    /// </summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>
    /// State.
    /// </summary>
    public AiEvalRunStatus Status { get; set; }

    /// <summary>
    /// Why it stopped early.
    /// </summary>
    [MaxLength(1000)]
    public string Error { get; set; }

    /// <summary>
    /// What is compared.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public List<AiEvalVariant> Variants { get; set; } = [];

    /// <summary>
    /// The cases as they were.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public List<AiEvalCase> Cases { get; set; } = [];

    /// <summary>
    /// The metrics as they were.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public List<AiEvalMetric> Metrics { get; set; } = [];

    /// <summary>
    /// When it was started by the user (UTC).
    /// </summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// Who started it.
    /// </summary>
    [MaxLength(100)]
    public string CreatedBy { get; set; }

    /// <summary>
    /// When it ended (UTC).
    /// </summary>
    public DateTime? FinishedAt { get; set; }

    /// <summary>
    /// The API instance that works on it.
    /// </summary>
    public Guid? HeldBy { get; set; }

    /// <summary>
    /// Until when (UTC, by the database's clock). Another instance goes on with the run after that.
    /// </summary>
    public DateTime? HeldUntil { get; set; }

    /// <summary>
    /// Answers it will have: cases times variants.
    /// </summary>
    public int Total { get; set; }
}

/// <summary>
/// The answer of one variant to one case.
/// </summary>
[Table(TableNames.AiEvalResults)]
[Index(nameof(RunId), nameof(VariantIndex), nameof(CaseIndex), IsUnique = true)]
public class AiEvalResult : BaseEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the project of the run.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// The run.
    /// </summary>
    public Guid RunId { get; set; }

    /// <summary>
    /// Place of the variant in the run.
    /// </summary>
    public int VariantIndex { get; set; }

    /// <summary>
    /// Place of the case in the run.
    /// </summary>
    public int CaseIndex { get; set; }

    /// <summary>
    /// The answer.
    /// </summary>
    public string Output { get; set; }

    /// <summary>
    /// Why there is no answer.
    /// </summary>
    public string Error { get; set; }

    /// <summary>
    /// Whether every metric passed.
    /// </summary>
    public bool Passed { get; set; }

    /// <summary>
    /// One entry per metric.
    /// </summary>
    [Column(TypeName = "jsonb")]
    public List<AiEvalScore> Scores { get; set; } = [];

    /// <summary>
    /// Model that answered.
    /// </summary>
    [MaxLength(200)]
    public string Model { get; set; }

    /// <summary>
    /// Input tokens of the answer, without the judge.
    /// </summary>
    public long? InputTokens { get; set; }

    /// <summary>
    /// Output tokens of the answer, without the judge.
    /// </summary>
    public long? OutputTokens { get; set; }

    /// <summary>
    /// Cost of the answer, without the judge. Null means unknown.
    /// </summary>
    [Precision(18, 6)]
    public decimal? Cost { get; set; }

    /// <summary>
    /// How long the answer took.
    /// </summary>
    public int DurationMs { get; set; }
}
