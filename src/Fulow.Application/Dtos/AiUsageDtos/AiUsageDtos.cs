namespace Fulow.Application.Dtos.AiUsageDtos;

/// <summary>
/// AI usage of the current project in a time range.
/// </summary>
public class AiUsageSummaryDto
{
    /// <summary>Start of the range (UTC, inclusive).</summary>
    public DateTime From { get; set; }

    /// <summary>End of the range (UTC, exclusive).</summary>
    public DateTime To { get; set; }

    /// <summary>Everything the project used.</summary>
    public AiUsageTotalsDto Project { get; set; }

    /// <summary>Usage by connection, or by the worker's own configuration.</summary>
    public List<AiUsageGroupDto> Connections { get; set; }

    /// <summary>Usage by workflow.</summary>
    public List<AiUsageGroupDto> Workflows { get; set; }

    /// <summary>Usage of the latest workflow runs.</summary>
    public List<AiUsageRunDto> Runs { get; set; }
}

/// <summary>
/// Added up usage.
/// </summary>
public class AiUsageTotalsDto
{
    /// <summary>Number of calls.</summary>
    public int Calls { get; set; }

    /// <summary>Reported input tokens.</summary>
    public long InputTokens { get; set; }

    /// <summary>Reported output tokens.</summary>
    public long OutputTokens { get; set; }

    /// <summary>Input tokens read from the prompt cache, part of <see cref="InputTokens"/>.</summary>
    public long CacheReadTokens { get; set; }

    /// <summary>Input tokens written to the prompt cache, part of <see cref="InputTokens"/>.</summary>
    public long CacheWriteTokens { get; set; }

    /// <summary>
    /// What the prompt cache saved compared with the full input price: cheaper reads less dearer writes. Zero where prices
    /// are unknown.
    /// </summary>
    public decimal CacheSaving { get; set; }

    /// <summary>Added up known costs. Null when there are calls and the cost of none is known.</summary>
    public decimal? Cost { get; set; }

    /// <summary>Calls whose cost is unknown and therefore not in <see cref="Cost"/>.</summary>
    public int UnknownCostCalls { get; set; }
}

/// <summary>
/// Usage of one connection or workflow.
/// </summary>
public class AiUsageGroupDto : AiUsageTotalsDto
{
    /// <summary>Id of the connection or workflow. Null for the worker's own configuration.</summary>
    public Guid? Id { get; set; }

    /// <summary>Its name. Null when it has been deleted.</summary>
    public string Name { get; set; }
}

/// <summary>
/// Usage of one workflow run.
/// </summary>
public class AiUsageRunDto : AiUsageTotalsDto
{
    /// <summary>Id of the run.</summary>
    public Guid RunId { get; set; }

    /// <summary>Workflow of the run.</summary>
    public Guid? WorkflowId { get; set; }

    /// <summary>Name of the workflow. Null when it has been deleted.</summary>
    public string WorkflowName { get; set; }

    /// <summary>Time of the run's last call.</summary>
    public DateTime LastCallAt { get; set; }
}
