using Microsoft.EntityFrameworkCore;
using Fulow.Domain.Enums;
using Milvasoft.Core.EntityBases.Concrete;
using Milvasoft.Fulow.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Fulow.Domain;

/// <summary>
/// One AI call that was answered: its tokens and, when the prices were known, its cost.
/// </summary>
/// <remarks>
/// Rows stay when the connection, the occurrence or the workflow is deleted, so they hold ids without foreign keys.
/// </remarks>
[Table(TableNames.AiUsages)]
[Index(nameof(ProjectId), nameof(CreatedAt))]
[Index(nameof(WorkflowId), nameof(CreatedAt))]
[Index(nameof(WorkflowRunId))]
[Index(nameof(DedupeKey), IsUnique = true)]
public class AiUsage : BaseEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the owning project.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// When the call was recorded (UTC).
    /// </summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// What made the call.
    /// </summary>
    public AiUsageSource Source { get; set; }

    /// <summary>
    /// What the call was for, such as <c>AiPromptJob</c> or <c>connection-test</c>.
    /// </summary>
    [MaxLength(100)]
    public string Operation { get; set; }

    /// <summary>
    /// The connection used. Null when the worker's own configuration was used.
    /// </summary>
    public Guid? ConnectionId { get; set; }

    /// <summary>
    /// Name of the connection, or of the worker's configuration.
    /// </summary>
    [MaxLength(100)]
    public string ConnectionName { get; set; }

    /// <summary>
    /// Provider that answered.
    /// </summary>
    [MaxLength(50)]
    public string Provider { get; set; }

    /// <summary>
    /// Model that answered.
    /// </summary>
    [MaxLength(200)]
    public string Model { get; set; }

    /// <summary>
    /// Input tokens, or null when the provider did not report them.
    /// </summary>
    public long? InputTokens { get; set; }

    /// <summary>
    /// Output tokens, or null when the provider did not report them.
    /// </summary>
    public long? OutputTokens { get; set; }

    /// <summary>
    /// Input tokens read from the prompt cache, part of <see cref="InputTokens"/>. Null when the provider did not say.
    /// </summary>
    public long? CacheReadTokens { get; set; }

    /// <summary>
    /// Input tokens written to the prompt cache, part of <see cref="InputTokens"/>. Null when the provider did not say.
    /// </summary>
    public long? CacheWriteTokens { get; set; }

    /// <summary>
    /// Price of a million input tokens the cost was computed with.
    /// </summary>
    [Precision(18, 6)]
    public decimal? InputPricePerMillion { get; set; }

    /// <summary>
    /// Price of a million output tokens the cost was computed with.
    /// </summary>
    [Precision(18, 6)]
    public decimal? OutputPricePerMillion { get; set; }

    /// <summary>
    /// Price of a million tokens read from the prompt cache the cost was computed with; the input price when null.
    /// </summary>
    [Precision(18, 6)]
    public decimal? CacheReadPricePerMillion { get; set; }

    /// <summary>
    /// Price of a million tokens written to the prompt cache the cost was computed with; the input price when null.
    /// </summary>
    [Precision(18, 6)]
    public decimal? CacheWritePricePerMillion { get; set; }

    /// <summary>
    /// Cost of the call. Null means unknown, which is not the same as zero.
    /// </summary>
    [Precision(18, 6)]
    public decimal? Cost { get; set; }

    /// <summary>
    /// What the call cost at most by an estimate of its tokens, when <see cref="Cost"/> is unknown and the prices are known. Only
    /// budgets count it, so that calls without token counts cannot be made for free.
    /// </summary>
    [Precision(18, 6)]
    public decimal? EstimatedCost { get; set; }

    /// <summary>
    /// Execution the call belongs to.
    /// </summary>
    public Guid? OccurrenceId { get; set; }

    /// <summary>
    /// Workflow the call belongs to.
    /// </summary>
    public Guid? WorkflowId { get; set; }

    /// <summary>
    /// Workflow run the call belongs to.
    /// </summary>
    public Guid? WorkflowRunId { get; set; }

    /// <summary>
    /// Workflow step the call belongs to.
    /// </summary>
    public Guid? WorkflowStepId { get; set; }

    /// <summary>
    /// User who asked for the call.
    /// </summary>
    [MaxLength(100)]
    public string UserName { get; set; }

    /// <summary>
    /// Keeps a worker result that is delivered twice from being counted twice.
    /// </summary>
    [MaxLength(200)]
    public string DedupeKey { get; set; }
}
