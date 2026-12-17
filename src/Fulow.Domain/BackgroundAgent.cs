using Microsoft.EntityFrameworkCore;
using Milvasoft.Core.EntityBases.Concrete;
using Milvasoft.Fulow.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Fulow.Domain;

/// <summary>What the background agent watches for.</summary>
public enum AgentEventType : byte
{
    /// <summary>An occurrence used up its retries.</summary>
    OccurrenceFailed = 0,

    /// <summary>A workflow run ended as failed.</summary>
    WorkflowRunFailed = 1,

    /// <summary>A worker stopped sending heartbeats.</summary>
    WorkerOffline = 2,

    /// <summary>A job turned itself off after too many failures.</summary>
    JobAutoDisabled = 3,

    /// <summary>An AI budget was reached.</summary>
    BudgetReached = 4,

    /// <summary>The daily summary of the project.</summary>
    Digest = 5,
}

/// <summary>Where a task of the background agent is.</summary>
public enum AgentTaskStatus : byte
{
    Queued = 0,
    Running = 1,
    Done = 2,
    Failed = 3,
    Skipped = 4,
}

/// <summary>Where a proposal of the background agent is.</summary>
public enum AgentProposalStatus : byte
{
    Pending = 0,
    Applied = 1,
    Rejected = 2,
    Failed = 3,
}

/// <summary>The background agent of a project: off until an administrator turns it on.</summary>
[Table(TableNames.AgentSettings)]
public class AgentSetting : BaseEntity<int>, IProjectScoped
{
    /// <summary>Id of the project; one row per project.</summary>
    public int ProjectId { get; set; }

    /// <summary>Whether it investigates at all.</summary>
    public bool IsEnabled { get; set; }

    /// <summary>The AI connection it uses; its default model.</summary>
    public Guid? ConnectionId { get; set; }

    /// <summary>The most it may spend a day, in the connection's currency; it stops when reached. Null: no limit of its own.</summary>
    [Column(TypeName = "decimal(18,6)")]
    public decimal? DailyLimit { get; set; }

    /// <summary>Hour of the day (UTC) of the daily summary; null for none.</summary>
    public int? DigestHour { get; set; }

    /// <summary>When the last daily summary was queued; one a day across servers.</summary>
    public DateTime? LastDigestAt { get; set; }

    /// <summary>When the daily limit was last reported, so that it is reported once a day.</summary>
    public DateTime? LastLimitNoticeAt { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>A rule of the background agent: which events open a task.</summary>
[Table(TableNames.AgentWatches)]
[Index(nameof(ProjectId), nameof(Event))]
public class AgentWatch : BaseEntity<Guid>, IProjectScoped
{
    public int ProjectId { get; set; }

    public AgentEventType Event { get; set; }

    /// <summary>Whether events of this type open tasks. Off by default.</summary>
    public bool IsEnabled { get; set; }

    /// <summary>Only events whose subject contains this text (a job, workflow or worker name); empty for all.</summary>
    [MaxLength(200)]
    public string Filter { get; set; }

    /// <summary>Within this many minutes the same problem adds to the open task instead of opening another.</summary>
    public int CooldownMinutes { get; set; } = 60;

    /// <summary>Hours (UTC) when no task is opened, from and to; both null for none.</summary>
    public int? QuietFrom { get; set; }

    public int? QuietTo { get; set; }

    public DateTime UpdatedAt { get; set; }
}

/// <summary>An investigation of the background agent, opened by an event or by the daily summary.</summary>
[Table(TableNames.AgentTasks)]
[Index(nameof(ProjectId), nameof(Fingerprint), nameof(CreatedAt))]
[Index(nameof(Status), nameof(WakeAt))]
public class AgentTask : BaseEntity<Guid>, IProjectScoped
{
    public int ProjectId { get; set; }

    public AgentEventType Event { get; set; }

    /// <summary>The problem it is about; the same problem within the cooldown adds to <see cref="Count"/>.</summary>
    [MaxLength(300)]
    public string Fingerprint { get; set; }

    /// <summary>One line: what happened.</summary>
    [MaxLength(300)]
    public string Subject { get; set; }

    /// <summary>What the event said, as text.</summary>
    public string Details { get; set; }

    /// <summary>How many times it happened.</summary>
    public int Count { get; set; } = 1;

    public AgentTaskStatus Status { get; set; }

    [MaxLength(200)]
    public string ClaimedBy { get; set; }

    public DateTime? ClaimExpiresAt { get; set; }

    public DateTime WakeAt { get; set; }

    public int Attempt { get; set; }

    /// <summary>What the agent found: the likely cause and what it suggests.</summary>
    public string Summary { get; set; }

    /// <summary>The tools it called, with short results, as JSON.</summary>
    public string Steps { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public DateTime? FinishedAt { get; set; }
}

/// <summary>A change the background agent suggests. It runs only when a user applies it, with that user's permissions.</summary>
[Table(TableNames.AgentProposals)]
[Index(nameof(ProjectId), nameof(Status), nameof(CreatedAt))]
public class AgentProposal : BaseEntity<Guid>, IProjectScoped
{
    /// <summary>Days a proposal can be applied.</summary>
    public const int ValidDays = 7;

    public int ProjectId { get; set; }

    public Guid TaskId { get; set; }

    [MaxLength(100)]
    public string ToolName { get; set; }

    /// <summary>The arguments, as JSON.</summary>
    public string Arguments { get; set; }

    /// <summary>Why the agent suggests it.</summary>
    [MaxLength(2000)]
    public string Reason { get; set; }

    public AgentProposalStatus Status { get; set; }

    /// <summary>What the tool answered when it was applied.</summary>
    public string Result { get; set; }

    [MaxLength(200)]
    public string DecidedBy { get; set; }

    public DateTime? DecidedAt { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime ExpiresAt { get; set; }
}
