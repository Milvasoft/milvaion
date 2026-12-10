using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Messaging;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Infrastructure.Persistence.Context;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Triggers.Sources;

/// <summary>
/// Runs the job of a polling trigger on its worker and reads its result when it ends. The job does the work with the
/// worker's own connections, for example a SQL query over a connection only the SQL worker knows.
/// </summary>
/// <remarks>
/// The occurrence is started like an agent starts a job: it is in the job's history and counted, but no user activity
/// is logged for it. The trigger keeps the occurrence it waits for in its runtime state.
/// </remarks>
public sealed class JobPollingSource(IServiceScopeFactory scopeFactory, TimeProvider timeProvider)
{
    /// <summary>
    /// What a polling trigger keeps while its job runs.
    /// </summary>
    public sealed record PendingJob(Guid OccurrenceId, DateTime StartedAt);

    /// <summary>
    /// The pending job in a runtime state, or null.
    /// </summary>
    public static PendingJob ReadState(string runtimeState)
    {
        if (string.IsNullOrWhiteSpace(runtimeState))
            return null;

        try
        {
            return JsonSerializer.Deserialize<PendingJob>(runtimeState, EventTriggerConfig.JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// The runtime state of a pending job.
    /// </summary>
    public static string WriteState(PendingJob pending) => pending == null ? null : JsonSerializer.Serialize(pending, EventTriggerConfig.JsonOptions);

    /// <summary>
    /// Starts the job.
    /// </summary>
    /// <returns>The occurrence.</returns>
    /// <exception cref="EventTriggerException">The job cannot run.</exception>
    public async Task<Guid> StartAsync(WorkflowTrigger trigger, Guid jobId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var dbContext = services.GetRequiredService<MilvaionDbContext>();

        var job = await dbContext.ScheduledJobs.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                 .FirstOrDefaultAsync(j => j.Id == jobId && j.ProjectId == trigger.ProjectId, cancellationToken)
                  ?? throw new EventTriggerException("The job to run does not exist in this project any more.");

        if (job.IsExternal)
            throw new EventTriggerException("An external job cannot be run by Milvaion.");

        if (!job.IsActive)
            throw new EventTriggerException($"The job '{job.DisplayName}' is not active.");

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var id = Guid.CreateVersion7();

        var occurrence = new JobOccurrence
        {
            Id = id,
            ProjectId = job.ProjectId,
            JobId = job.Id,
            JobName = job.JobNameInWorker,
            JobDisplayName = job.DisplayName,
            ZombieTimeoutMinutes = job.ZombieTimeoutMinutes,
            JobVersion = job.Version,
            CorrelationId = id,
            Status = JobOccurrenceStatus.Queued,
            CreatedAt = now,
        };

        dbContext.JobOccurrences.Add(occurrence);
        await dbContext.SaveChangesAsync(cancellationToken);

        var stats = services.GetService<IStatsStore>();

        if (stats != null)
        {
            await stats.IncrementTotalOccurrencesAsync(CancellationToken.None);
            await stats.IncrementStatusCounterAsync(JobOccurrenceStatus.Queued, CancellationToken.None);
            await stats.TrackExecutionAsync(occurrence.Id, CancellationToken.None);
        }

        string failure = null;

        try
        {
            if (!await services.GetRequiredService<IJobPublisher>().PublishJobAsync(job, occurrence.Id, cancellationToken))
                failure = "The job could not be queued because the message broker is unavailable.";
        }
        catch (SecretResolutionException ex)
        {
            failure = ex.Message;
        }

        if (failure == null)
            return occurrence.Id;

        var failed = await dbContext.JobOccurrences.Where(o => o.Id == occurrence.Id && o.Status == JobOccurrenceStatus.Queued)
                                                   .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, JobOccurrenceStatus.Failed)
                                                                             .SetProperty(o => o.Exception, failure)
                                                                             .SetProperty(o => o.EndTime, (DateTime?)timeProvider.GetUtcNow().UtcDateTime), CancellationToken.None);

        if (failed > 0 && stats != null)
            await stats.UpdateStatusCountersAsync(JobOccurrenceStatus.Queued, JobOccurrenceStatus.Failed, CancellationToken.None);

        throw new EventTriggerException(failure);
    }

    /// <summary>
    /// The event of the occurrence once it ended: <c>{ occurrenceId, status, result, error }</c>; null while it runs.
    /// </summary>
    /// <exception cref="EventTriggerException">The occurrence is gone.</exception>
    public async Task<JsonObject> ReadAsync(Guid occurrenceId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var occurrence = await dbContext.JobOccurrences.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                        .Where(o => o.Id == occurrenceId)
                                        .Select(o => new { o.Id, o.Status, o.Result, o.Exception })
                                        .FirstOrDefaultAsync(cancellationToken)
                         ?? throw new EventTriggerException("The job's occurrence was deleted before it ended.");

        if (occurrence.Status is JobOccurrenceStatus.Queued or JobOccurrenceStatus.Running)
            return null;

        return new JsonObject
        {
            ["occurrenceId"] = occurrence.Id.ToString(),
            ["status"] = occurrence.Status.ToString(),
            ["result"] = FlowTriggerEvents.ParseResult(occurrence.Result),
            ["error"] = occurrence.Exception,
        };
    }

    /// <summary>
    /// The last occurrence of the job that ended, as an event, for a test; null when it never ran.
    /// </summary>
    public async Task<JsonObject> LastAsync(Guid jobId, int projectId, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var id = await dbContext.JobOccurrences.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                .Where(o => o.JobId == jobId && o.ProjectId == projectId && o.Status != JobOccurrenceStatus.Queued && o.Status != JobOccurrenceStatus.Running)
                                .OrderByDescending(o => o.CreatedAt)
                                .Select(o => (Guid?)o.Id)
                                .FirstOrDefaultAsync(cancellationToken);

        return id is Guid occurrenceId ? await ReadAsync(occurrenceId, cancellationToken) : null;
    }
}
