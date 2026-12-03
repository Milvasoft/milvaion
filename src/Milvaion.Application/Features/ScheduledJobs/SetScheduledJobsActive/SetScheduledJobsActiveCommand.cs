using Milvasoft.Components.CQRS.Command;

namespace Milvaion.Application.Features.ScheduledJobs.SetScheduledJobsActive;

/// <summary>
/// Switches many jobs on or off at once: the selected ones, the ones with a tag, the ones of a worker, or all of them.
/// Works in the current project. External jobs (Quartz.NET, Hangfire) are never changed: their scheduler owns them.
/// </summary>
public record SetScheduledJobsActiveCommand : ICommand<SetScheduledJobsActiveResult>
{
    /// <summary>
    /// True switches the jobs on, false switches them off.
    /// </summary>
    public bool IsActive { get; set; }

    /// <summary>
    /// Ids of the selected jobs.
    /// </summary>
    public List<Guid> JobIds { get; set; }

    /// <summary>
    /// Only jobs that carry this tag.
    /// </summary>
    public string Tag { get; set; }

    /// <summary>
    /// Only jobs of this worker.
    /// </summary>
    public string WorkerId { get; set; }

    /// <summary>
    /// Every job of the current project. Cannot be combined with the other filters.
    /// </summary>
    public bool All { get; set; }
}

/// <summary>
/// What a bulk switch changed.
/// </summary>
public record SetScheduledJobsActiveResult
{
    /// <summary>
    /// Jobs that matched the filter.
    /// </summary>
    public int Matched { get; set; }

    /// <summary>
    /// Jobs whose state changed. The others already were in the requested state.
    /// </summary>
    public int Changed { get; set; }

    /// <summary>
    /// External jobs that matched and were left alone.
    /// </summary>
    public int SkippedExternal { get; set; }

    /// <summary>
    /// Ids of the jobs that changed.
    /// </summary>
    public List<Guid> ChangedJobIds { get; set; } = [];
}
