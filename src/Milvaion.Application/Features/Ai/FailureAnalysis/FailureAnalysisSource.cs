using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Interfaces.Secrets;
using System.Text;

namespace Milvaion.Application.Features.Ai.FailureAnalysis;

/// <summary>
/// Collects and masks the data of a failed execution.
/// </summary>
public class FailureAnalysisSource(IMilvaionDbContextAccessor dbContextAccessor, ISecretResolver secretResolver, ISecretMasker secretMasker)
{
    private const int _maxLogs = 200;

    private static readonly JobOccurrenceStatus[] _failedStatuses = [JobOccurrenceStatus.Failed, JobOccurrenceStatus.TimedOut, JobOccurrenceStatus.Unknown];

    /// <summary>
    /// What is sent for an execution, and what it belongs to. The prompt is null when the execution did not fail; the result is
    /// null when the project has no such execution.
    /// </summary>
    public async Task<FailureAnalysisData> CollectAsync(Guid occurrenceId, CancellationToken cancellationToken)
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
            return null;

        var data = new FailureAnalysisData { OccurrenceId = occurrence.Id, WorkflowId = occurrence.WorkflowId, WorkflowRunId = occurrence.WorkflowRunId, WorkflowStepId = occurrence.WorkflowStepId };

        if (!_failedStatuses.Contains(occurrence.Status))
            return data;

        // What the failed run was given, when it was kept; otherwise the job's present data.
        var jobData = await dbContext.Set<FailedOccurrence>()
                                     .Where(f => f.OccurrenceId == occurrenceId)
                                     .OrderByDescending(f => f.FailedAt)
                                     .Select(f => f.JobData)
                                     .FirstOrDefaultAsync(cancellationToken)
                      ?? await dbContext.Set<ScheduledJob>().Where(j => j.Id == occurrence.JobId).Select(j => j.JobData).FirstOrDefaultAsync(cancellationToken);

        var logs = await dbContext.Set<JobOccurrenceLog>()
                                  .AsNoTracking()
                                  .Where(l => l.OccurrenceId == occurrenceId)
                                  .OrderByDescending(l => l.Timestamp)
                                  .Take(_maxLogs)
                                  .Select(l => new { l.Timestamp, l.Level, l.Message })
                                  .ToListAsync(cancellationToken);

        await RegisterSecretsAsync(occurrence.ProjectId, jobData, cancellationToken);

        var execution = new StringBuilder();

        execution.Append("Job: ").Append(occurrence.JobDisplayName).Append(" (").Append(occurrence.JobName).Append(")\n")
                 .Append("Worker: ").Append(occurrence.WorkerId).Append('\n')
                 .Append("Status: ").Append(occurrence.Status).Append('\n')
                 .Append("Started: ").Append(occurrence.StartTime?.ToString("O")).Append('\n')
                 .Append("Ended: ").Append(occurrence.EndTime?.ToString("O")).Append('\n')
                 .Append("Duration: ").Append(occurrence.DurationMs).Append(" ms");

        var logText = string.Join('\n', logs.AsEnumerable().Reverse().Select(l => $"{l.Timestamp:O} [{l.Level}] {l.Message}"));

        return data with
        {
            Prompt = FailureAnalysisPrompt.Build(
            [
                ("execution", secretMasker.Mask(execution.ToString()), 2_000, false),
                ("exception", secretMasker.Mask(occurrence.Exception), 8_000, false),
                ("job data", secretMasker.Mask(jobData), 8_000, false),
                ("result", secretMasker.Mask(occurrence.Result), 8_000, false),
                ("logs", secretMasker.Mask(logText), 24_000, true)
            ])
        };
    }

    /// <summary>
    /// The masker knows only values this instance resolved lately. Reading the project's secrets and those of the job again
    /// makes sure it knows all of them, whichever instance dispatched the job and however long ago.
    /// </summary>
    private async Task RegisterSecretsAsync(int projectId, string jobData, CancellationToken cancellationToken)
    {
        var names = await dbContextAccessor.GetDbContext().Set<ProjectSecret>().Where(s => s.ProjectId == projectId).Select(s => s.Name).ToListAsync(cancellationToken);

        foreach (var reference in names.Select(n => $"db:{n}").Concat(SecretReferences.Find(jobData)).Distinct())
        {
            try
            {
                await secretResolver.ResolveAsync(SecretReferences.Format(reference), projectId, cancellationToken);
            }
            catch (SecretResolutionException)
            {
                // Deleted or unreachable: its value is not known here. Values were also masked when the run reported them.
            }
        }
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
    public FailureAnalysisPrompt Prompt { get; init; }
}
