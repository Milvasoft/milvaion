using Microsoft.EntityFrameworkCore;
using System.Text;

namespace Milvaion.Application.Features.Ai.FailureAnalysis;

/// <summary>
/// Collects and masks the data of a failed execution.
/// </summary>
public class FailureAnalysisSource(IMilvaionDbContextAccessor dbContextAccessor, ProjectSecretMasking masking)
{
    private const int _maxLogs = 200;

    private static readonly JobOccurrenceStatus[] _failedStatuses = [JobOccurrenceStatus.Failed, JobOccurrenceStatus.TimedOut, JobOccurrenceStatus.Unknown];

    /// <summary>
    /// What is sent for an execution, and what it belongs to. The prompt is null when the execution did not fail; the result is
    /// null when the project has no such execution.
    /// </summary>
    public async Task<FailureAnalysisData> CollectAsync(Guid occurrenceId, CancellationToken cancellationToken)
    {
        var (data, sections) = await CollectSectionsAsync(occurrenceId, cancellationToken);

        return sections == null ? data : data with { Prompt = FailureAnalysisPrompt.Build(sections) };
    }

    /// <summary>
    /// The masked sections of a failed execution, for calls that ask more than why it failed. The sections are null when
    /// the execution did not fail; the result is null when the project has no such execution.
    /// </summary>
    public async Task<(FailureAnalysisData Data, List<(string Name, string Text, int MaxLength, bool KeepEnd)> Sections)> CollectSectionsAsync(Guid occurrenceId, CancellationToken cancellationToken)
    {
        var dbContext = dbContextAccessor.GetDbContext();

        var occurrence = await dbContext.Set<JobOccurrence>()
                                        .AsNoTracking()
                                        .Where(o => o.Id == occurrenceId)
                                        .Select(o => new
                                        {
                                            o.Id,
                                            o.ProjectId,
                                            o.JobId,
                                            o.JobName,
                                            o.JobDisplayName,
                                            o.WorkerId,
                                            o.Status,
                                            o.StartTime,
                                            o.EndTime,
                                            o.DurationMs,
                                            o.Exception,
                                            o.Result,
                                            o.WorkflowRunId,
                                            o.WorkflowStepId,
                                            WorkflowId = (Guid?)o.WorkflowRun.WorkflowId
                                        })
                                        .FirstOrDefaultAsync(cancellationToken);

        if (occurrence == null)
            return (null, null);

        var data = new FailureAnalysisData { OccurrenceId = occurrence.Id, WorkflowId = occurrence.WorkflowId, WorkflowRunId = occurrence.WorkflowRunId, WorkflowStepId = occurrence.WorkflowStepId };

        if (!_failedStatuses.Contains(occurrence.Status))
            return (data, null);

        var job = await dbContext.Set<ScheduledJob>()
                                 .AsNoTracking()
                                 .Where(j => j.Id == occurrence.JobId)
                                 .Select(j => new { j.DisplayName, j.JobData })
                                 .FirstOrDefaultAsync(cancellationToken);

        // What the failed run was given, when it was kept; otherwise the job's present data.
        var jobData = await dbContext.Set<FailedOccurrence>()
                                     .Where(f => f.OccurrenceId == occurrenceId)
                                     .OrderByDescending(f => f.FailedAt)
                                     .Select(f => f.JobData)
                                     .FirstOrDefaultAsync(cancellationToken)
                      ?? job?.JobData;

        var logs = await dbContext.Set<JobOccurrenceLog>()
                                  .AsNoTracking()
                                  .Where(l => l.OccurrenceId == occurrenceId)
                                  .OrderByDescending(l => l.Timestamp)
                                  .Take(_maxLogs)
                                  .Select(l => new { l.Timestamp, l.Level, l.Message })
                                  .ToListAsync(cancellationToken);

        await masking.LearnAsync(occurrence.ProjectId, jobData, cancellationToken);

        var execution = new StringBuilder();

        // Not every execution carries the name its job had, steps of workflows for one.
        var jobName = occurrence.JobDisplayName ?? job?.DisplayName;

        execution.Append("Job: ").Append(jobName == null ? occurrence.JobName : $"{jobName} ({occurrence.JobName})").Append('\n')
                 .Append("Worker: ").Append(occurrence.WorkerId).Append('\n')
                 .Append("Status: ").Append(occurrence.Status).Append('\n')
                 .Append("Started: ").Append(occurrence.StartTime?.ToString("O")).Append('\n')
                 .Append("Ended: ").Append(occurrence.EndTime?.ToString("O")).Append('\n')
                 .Append("Duration: ").Append(occurrence.DurationMs).Append(" ms");

        var logText = string.Join('\n', logs.AsEnumerable().Reverse().Select(l => $"{l.Timestamp:O} [{l.Level}] {l.Message}"));

        return (data,
        [
            ("execution", masking.Mask(execution.ToString()), 2_000, false),
            ("exception", masking.Mask(occurrence.Exception), 8_000, false),
            ("job data", masking.Mask(jobData), 8_000, false),
            ("result", masking.Mask(occurrence.Result), 8_000, false),
            ("logs", masking.Mask(logText), 24_000, true)
        ]);
    }
}

/// <summary>
/// Collected data of an execution.
/// </summary>
public sealed record FailureAnalysisData
{
    /// <summary>Id of the execution.</summary>
    public Guid OccurrenceId { get; init; }

    /// <summary>Workflow of the execution.</summary>
    public Guid? WorkflowId { get; init; }

    /// <summary>Workflow run of the execution.</summary>
    public Guid? WorkflowRunId { get; init; }

    /// <summary>Workflow step of the execution.</summary>
    public Guid? WorkflowStepId { get; init; }

    /// <summary>The text to send, or null when the execution did not fail.</summary>
    public UntrustedDataPrompt Prompt { get; init; }
}
