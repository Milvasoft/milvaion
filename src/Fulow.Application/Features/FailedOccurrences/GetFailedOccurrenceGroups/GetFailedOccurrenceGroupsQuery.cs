using Milvasoft.Components.CQRS.Query;

namespace Fulow.Application.Features.FailedOccurrences.GetFailedOccurrenceGroups;

/// <summary>
/// Groups failures by the error they ended with, so that many of them can be read, and resolved, at once.
/// </summary>
public record GetFailedOccurrenceGroupsQuery : IQuery<FailedOccurrenceGroupsDto>
{
    /// <summary>Only failures of this job.</summary>
    public Guid? JobId { get; set; }

    /// <summary>Only resolved or only open failures.</summary>
    public bool? Resolved { get; set; }

    /// <summary>Only failures at or after this UTC time.</summary>
    public DateTime? Since { get; set; }

    /// <summary>Only failures at or before this UTC time.</summary>
    public DateTime? Until { get; set; }
}

/// <summary>
/// Failures grouped by their error.
/// </summary>
/// <param name="TotalCount">Failures that match.</param>
/// <param name="ReadCount">Failures that were read and grouped: the newest ones.</param>
/// <param name="Groups">The groups, largest first.</param>
public record FailedOccurrenceGroupsDto(int TotalCount, int ReadCount, List<FailedOccurrenceGroupDto> Groups);

/// <summary>
/// Failures with the same error.
/// </summary>
/// <param name="Count">Failures in the group.</param>
/// <param name="Error">The start of the newest one's error.</param>
/// <param name="Jobs">Names of the jobs.</param>
/// <param name="FirstFailedAt">When the oldest one failed (UTC).</param>
/// <param name="LastFailedAt">When the newest one failed (UTC).</param>
/// <param name="Ids">Ids of the failures, newest first. Fewer than <paramref name="Count"/> when there are very many.</param>
public record FailedOccurrenceGroupDto(int Count, string Error, List<string> Jobs, DateTime FirstFailedAt, DateTime LastFailedAt, List<Guid> Ids);
