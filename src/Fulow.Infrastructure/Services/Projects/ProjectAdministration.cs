using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Fulow.Application.Dtos.ProjectDtos;
using Fulow.Application.Features.Projects.Moving;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Coordination;
using Fulow.Domain;
using Fulow.Infrastructure.Persistence.Context;

namespace Fulow.Infrastructure.Services.Projects;

/// <summary>
/// Default <see cref="IProjectAdministration"/>. Works across projects: every query names its project explicitly and
/// ignores the project filter, and writes run in a system scope.
/// </summary>
public sealed class ProjectAdministration(FulowDbContext dbContext,
                                          IProjectContext projectContext,
                                          Application.Interfaces.Secrets.ISecretCipher cipher,
                                          ISchedulerStore schedulerStore,
                                          ILogger<ProjectAdministration> logger,
                                          IWorkerStore workerStore = null,
                                          IWorkerProjectDirectory workerProjects = null,
                                          Milvasoft.Core.Abstractions.Localization.IMilvaLocalizer localizer = null) : IProjectAdministration
{
    /// <summary>Executions and runs are counted up to this many; more shows as this number.</summary>
    public const int HistoryCountCap = 100_000;

    private static readonly string[] _projectFilter = [FulowDbContext.ProjectFilterName];

    private static readonly StringComparer _names = StringComparer.OrdinalIgnoreCase;

    private IQueryable<T> All<T>() where T : class => dbContext.Set<T>().IgnoreQueryFilters(_projectFilter).AsNoTracking();

    #region Usage

    /// <inheritdoc/>
    public async Task<Dictionary<int, ProjectUsageDto>> GetUsageAsync(IReadOnlyCollection<int> projectIds, bool countHistory, CancellationToken cancellationToken = default)
    {
        var ids = projectIds.Distinct().ToList();
        var result = ids.ToDictionary(id => id, _ => new ProjectUsageDto());

        async Task<Dictionary<int, int>> CountAsync<T>() where T : class, IProjectScoped
            => await All<T>().Where(e => ids.Contains(e.ProjectId))
                             .GroupBy(e => e.ProjectId)
                             .Select(g => new { g.Key, Count = g.Count() })
                             .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);

        async Task<Dictionary<int, int>> CountOptionalAsync<T>() where T : class, IOptionalProjectScoped
            => await dbContext.Set<T>().IgnoreQueryFilters().AsNoTracking()
                              .Where(e => e.ProjectId != null && ids.Contains(e.ProjectId.Value))
                              .GroupBy(e => e.ProjectId.Value)
                              .Select(g => new { g.Key, Count = g.Count() })
                              .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);

        var jobs = await CountAsync<ScheduledJob>();
        var workflows = await CountAsync<Workflow>();
        var secrets = await CountAsync<ProjectSecret>();
        var apiKeys = await CountOptionalAsync<FulowApiKey>();

        var others = new[]
        {
            await CountAsync<AiConnection>(),
            await CountAsync<ConnectorConnection>(),
            await CountAsync<Connector>(),
            await CountAsync<ExclusionCalendar>(),
            await CountAsync<AiBudget>(),
            await CountAsync<AiEvalDataset>(),
            await CountAsync<KnowledgeBase>(),
            await CountAsync<MetricReport>(),
            await CountOptionalAsync<NotificationChannel>(),
        };

        foreach (var (id, usage) in result)
        {
            usage.Jobs = jobs.GetValueOrDefault(id);
            usage.Workflows = workflows.GetValueOrDefault(id);
            usage.Secrets = secrets.GetValueOrDefault(id);
            usage.ApiKeys = apiKeys.GetValueOrDefault(id);
            usage.Other = others.Sum(o => o.GetValueOrDefault(id));

            if (countHistory)
            {
                // Through the job and workflow ids, which are indexed, and capped: the history tables can be very large.
                usage.Occurrences = await All<JobOccurrence>().Where(o => All<ScheduledJob>().Where(j => j.ProjectId == id).Select(j => j.Id).Contains(o.JobId))
                                                              .Take(HistoryCountCap)
                                                              .LongCountAsync(cancellationToken);

                usage.WorkflowRuns = await All<WorkflowRun>().Where(r => All<Workflow>().Where(w => w.ProjectId == id).Select(w => w.Id).Contains(r.WorkflowId))
                                                             .Take(HistoryCountCap)
                                                             .LongCountAsync(cancellationToken);
            }
        }

        return result;
    }

    #endregion

    #region Move

    /// <inheritdoc/>
    public async Task<ProjectMoveSnapshot> LoadMoveSnapshotAsync(int sourceProjectId, int targetProjectId, CancellationToken cancellationToken = default)
    {
        var projects = await dbContext.Projects.AsNoTracking()
                                               .Where(p => p.Id == sourceProjectId || p.Id == targetProjectId)
                                               .Select(p => new { p.Id, p.Name, Archived = p.ArchivedAt != null })
                                               .ToListAsync(cancellationToken);

        var source = projects.Find(p => p.Id == sourceProjectId);
        var target = projects.Find(p => p.Id == targetProjectId);

        if (source is null || target is null)
            return new ProjectMoveSnapshot { SourceName = source?.Name, TargetName = target?.Name };

        var activeStatuses = new[] { JobOccurrenceStatus.Queued, JobOccurrenceStatus.Running };
        var activeRunStatuses = new[] { WorkflowStatus.Pending, WorkflowStatus.Running };

        var jobs = await All<ScheduledJob>().Where(j => j.ProjectId == sourceProjectId)
                                            .Select(j => new
                                            {
                                                j.Id,
                                                Name = j.DisplayName ?? j.JobNameInWorker,
                                                j.JobData,
                                                j.JobNameInWorker,
                                                j.WorkerId,
                                                j.ExclusionCalendarIds,
                                                Active = All<JobOccurrence>().Count(o => o.JobId == j.Id && activeStatuses.Contains(o.Status))
                                            })
                                            .ToListAsync(cancellationToken);

        var jobIds = jobs.Select(j => j.Id).ToList();

        var occurrenceCounts = jobIds.Count == 0
            ? []
            : await All<JobOccurrence>().Where(o => jobIds.Contains(o.JobId))
                                        .GroupBy(o => o.JobId)
                                        .Select(g => new { g.Key, Count = g.LongCount() })
                                        .ToDictionaryAsync(g => g.Key, g => g.Count, cancellationToken);

        var workflows = await All<Workflow>().Where(w => w.ProjectId == sourceProjectId)
                                             .Select(w => new
                                             {
                                                 w.Id,
                                                 w.Name,
                                                 w.Definition,
                                                 w.DraftDefinition,
                                                 Active = All<WorkflowRun>().Count(r => r.WorkflowId == w.Id && activeRunStatuses.Contains(r.Status)),
                                                 Runs = All<WorkflowRun>().LongCount(r => r.WorkflowId == w.Id)
                                             })
                                             .ToListAsync(cancellationToken);

        async Task<HashSet<string>> NamesAsync<T>(int projectId, System.Linq.Expressions.Expression<Func<T, string>> name) where T : class, IProjectScoped
            => new(await All<T>().Where(e => e.ProjectId == projectId).Select(name).ToListAsync(cancellationToken), _names);

        var sourceAi = await All<AiConnection>().Where(c => c.ProjectId == sourceProjectId).Select(c => new { c.Name, c.SecretName }).ToListAsync(cancellationToken);
        var sourceConnections = await All<ConnectorConnection>().Where(c => c.ProjectId == sourceProjectId).Select(c => new { c.Name, c.ConnectorKey, c.Secrets }).ToListAsync(cancellationToken);
        var sourceCalendars = await All<ExclusionCalendar>().Where(c => c.ProjectId == sourceProjectId).Select(c => new { c.Id, c.Name }).ToListAsync(cancellationToken);

        var channels = await dbContext.NotificationChannels.IgnoreQueryFilters(_projectFilter).AsNoTracking()
                                                           .Where(c => c.ProjectId == null || c.ProjectId == targetProjectId)
                                                           .Select(c => c.Name)
                                                           .ToListAsync(cancellationToken);

        HashSet<string> registeredWorkers = [];

        if (workerStore is not null)
        {
            using (projectContext.EnterSystemScope())
                registeredWorkers = [.. (await workerStore.GetAllWorkersAsync(cancellationToken)).Select(w => w.WorkerId.ToLowerInvariant())];
        }

        var gatewayProjects = workerProjects is null ? new Dictionary<string, int>() : await workerProjects.GetGatewayProjectsAsync(cancellationToken);

        return new ProjectMoveSnapshot
        {
            GatewayProjects = gatewayProjects,
            RegisteredWorkers = registeredWorkers,
            SourceName = source.Name,
            TargetName = target.Name,
            SourceArchived = source.Archived,
            TargetArchived = target.Archived,
            SourceJobs = [.. jobs.Select(j => new ProjectMoveJob(j.Id, j.Name, j.JobData, j.JobNameInWorker, j.WorkerId, j.ExclusionCalendarIds ?? [], j.Active, occurrenceCounts.GetValueOrDefault(j.Id)))],
            SourceWorkflows = [.. workflows.Select(w => new ProjectMoveWorkflow(w.Id, w.Name, w.Definition, w.DraftDefinition, w.Active, w.Runs))],
            SourceSecrets = await NamesAsync<ProjectSecret>(sourceProjectId, s => s.Name),
            TargetSecrets = await NamesAsync<ProjectSecret>(targetProjectId, s => s.Name),
            SourceAiConnections = sourceAi.ToDictionary(c => c.Name, c => c.SecretName, _names),
            TargetAiConnections = await NamesAsync<AiConnection>(targetProjectId, c => c.Name),
            SourceConnections = sourceConnections.ToDictionary(c => c.Name, c => new ProjectMoveConnection(c.Name, c.ConnectorKey, [.. (c.Secrets ?? []).Values]), _names),
            TargetConnections = await NamesAsync<ConnectorConnection>(targetProjectId, c => c.Name),
            SourceConnectorKeys = await NamesAsync<Connector>(sourceProjectId, c => c.Key),
            TargetConnectorKeys = await NamesAsync<Connector>(targetProjectId, c => c.Key),
            SourceCalendars = sourceCalendars.ToDictionary(c => c.Id, c => c.Name),
            TargetCalendars = await NamesAsync<ExclusionCalendar>(targetProjectId, c => c.Name),
            TargetChannels = new HashSet<string>(channels, _names)
        };
    }

    /// <inheritdoc/>
    public async Task<ProjectMovePlanDto> MoveAsync(ProjectMoveRequest request, CancellationToken cancellationToken = default)
    {
        using var systemScope = projectContext.EnterSystemScope();

        var strategy = dbContext.Database.CreateExecutionStrategy();

        ProjectMovePlanDto plan = null;

        await strategy.ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();

            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

            // Planned again inside the transaction, so nothing that changed since the preview slips through.
            var snapshot = await LoadMoveSnapshotAsync(request.SourceProjectId, request.TargetProjectId, cancellationToken);

            plan = ProjectMovePlanner.Plan(request, snapshot, localizer);

            if (!plan.CanMove)
            {
                await transaction.RollbackAsync(cancellationToken);
                return;
            }

            var calendarMap = await CopyDependenciesAsync(request, snapshot, plan, cancellationToken);

            await MoveRowsAsync(request.TargetProjectId, [.. plan.Jobs.Select(j => j.Id)], [.. plan.Workflows.Select(w => w.Id)], calendarMap, plan, cancellationToken);

            await transaction.CommitAsync(cancellationToken);

            plan.Moved = true;
        });

        if (plan.Moved && plan.Jobs.Count > 0)
        {
            // The dispatcher caches jobs, project included: the next run must load them again.
            try
            {
                await schedulerStore.RemoveCachedJobsBulkAsync(plan.Jobs.Select(j => j.Id), cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Moved jobs could not be removed from the scheduler cache; they are reloaded when the cache entry expires.");
            }
        }

        return plan;
    }

    /// <summary>
    /// Copies what the plan marks <see cref="ProjectMoveDependencyStatus.Copy"/>. Returns the target id of every source
    /// calendar the moved jobs use, copied or found by name.
    /// </summary>
    private async Task<Dictionary<Guid, Guid>> CopyDependenciesAsync(ProjectMoveRequest request, ProjectMoveSnapshot snapshot, ProjectMovePlanDto plan, CancellationToken cancellationToken)
    {
        var source = request.SourceProjectId;
        var target = request.TargetProjectId;

        List<string> Names(ProjectMoveResourceKind kind, ProjectMoveDependencyStatus status)
            => [.. plan.Dependencies.Where(d => d.Kind == kind && d.Status == status).Select(d => d.Name.ToLowerInvariant())];

        var secrets = Names(ProjectMoveResourceKind.Secret, ProjectMoveDependencyStatus.Copy);

        foreach (var secret in await dbContext.Secrets.IgnoreQueryFilters(_projectFilter).AsNoTracking().Where(s => s.ProjectId == source && secrets.Contains(s.Name.ToLower())).ToListAsync(cancellationToken))
        {
            // A value is bound to its project and name, so the copy is encrypted again for the target.
            var value = cipher.Decrypt(secret.EncryptedValue, secret.KeyId, Application.Interfaces.Secrets.ISecretCipher.ContextFor(source, secret.Name));

            (secret.EncryptedValue, secret.KeyId) = cipher.Encrypt(value, Application.Interfaces.Secrets.ISecretCipher.ContextFor(target, secret.Name));
            secret.Id = Guid.CreateVersion7();
            secret.ProjectId = target;
            dbContext.Secrets.Add(secret);
        }

        var aiConnections = Names(ProjectMoveResourceKind.AiConnection, ProjectMoveDependencyStatus.Copy);

        foreach (var connection in await dbContext.AiConnections.IgnoreQueryFilters(_projectFilter).AsNoTracking().Where(c => c.ProjectId == source && aiConnections.Contains(c.Name.ToLower())).ToListAsync(cancellationToken))
        {
            connection.Id = Guid.CreateVersion7();
            connection.ProjectId = target;
            dbContext.AiConnections.Add(connection);
        }

        var connectors = Names(ProjectMoveResourceKind.Connector, ProjectMoveDependencyStatus.Copy);

        // Every version, so a job pinned to one keeps working.
        foreach (var connector in await dbContext.Connectors.IgnoreQueryFilters(_projectFilter).AsNoTracking().Where(c => c.ProjectId == source && connectors.Contains(c.Key.ToLower())).ToListAsync(cancellationToken))
        {
            connector.Id = Guid.CreateVersion7();
            connector.ProjectId = target;
            dbContext.Connectors.Add(connector);
        }

        var connections = Names(ProjectMoveResourceKind.ConnectorConnection, ProjectMoveDependencyStatus.Copy);

        foreach (var connection in await dbContext.ConnectorConnections.IgnoreQueryFilters(_projectFilter).AsNoTracking().Where(c => c.ProjectId == source && connections.Contains(c.Name.ToLower())).ToListAsync(cancellationToken))
        {
            connection.Id = Guid.CreateVersion7();
            connection.ProjectId = target;
            dbContext.ConnectorConnections.Add(connection);
        }

        var calendarMap = new Dictionary<Guid, Guid>();
        var usedCalendars = plan.Dependencies.Where(d => d.Kind == ProjectMoveResourceKind.Calendar).Select(d => d.Name.ToLowerInvariant()).ToList();

        if (usedCalendars.Count > 0)
        {
            var targetCalendars = await dbContext.ExclusionCalendars.IgnoreQueryFilters(_projectFilter).AsNoTracking()
                                                                    .Where(c => c.ProjectId == target && usedCalendars.Contains(c.Name.ToLower()))
                                                                    .Select(c => new { c.Id, c.Name })
                                                                    .ToListAsync(cancellationToken);

            var copies = Names(ProjectMoveResourceKind.Calendar, ProjectMoveDependencyStatus.Copy);

            foreach (var calendar in await dbContext.ExclusionCalendars.IgnoreQueryFilters(_projectFilter).AsNoTracking().Where(c => c.ProjectId == source && usedCalendars.Contains(c.Name.ToLower())).ToListAsync(cancellationToken))
            {
                var existing = targetCalendars.Find(c => _names.Equals(c.Name, calendar.Name));

                if (existing is not null)
                {
                    calendarMap[calendar.Id] = existing.Id;
                    continue;
                }

                if (!copies.Contains(calendar.Name.ToLowerInvariant()))
                    continue;

                var sourceId = calendar.Id;

                calendar.Id = Guid.CreateVersion7();
                calendar.ProjectId = target;
                dbContext.ExclusionCalendars.Add(calendar);

                calendarMap[sourceId] = calendar.Id;
            }
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return calendarMap;
    }

    private async Task MoveRowsAsync(int target, List<Guid> jobIds, List<Guid> workflowIds, Dictionary<Guid, Guid> calendarMap, ProjectMovePlanDto plan, CancellationToken cancellationToken)
    {
        var runIds = All<WorkflowRun>().Where(r => workflowIds.Contains(r.WorkflowId)).Select(r => r.Id);
        var stepRunIds = All<WorkflowStepRun>().Where(s => runIds.Contains(s.RunId)).Select(s => s.Id);

        // An execution follows its workflow run when it has one, and its job otherwise. Executions of moved jobs inside
        // runs that stay behind stay with those runs.
        var occurrenceIds = All<JobOccurrence>().Where(o => o.WorkflowRunId == null ? jobIds.Contains(o.JobId) : runIds.Contains(o.WorkflowRunId.Value))
                                                .Select(o => o.Id);

        var stayingStepExecutions = jobIds.Count == 0
            ? 0
            : await All<JobOccurrence>().Where(o => jobIds.Contains(o.JobId) && o.WorkflowRunId != null && !runIds.Contains(o.WorkflowRunId.Value)).CountAsync(cancellationToken);

        if (stayingStepExecutions > 0)
            plan.Warnings.Add($"{stayingStepExecutions} past step execution(s) of the moved jobs belong to workflow runs that stay in the source project, and stay there with them.");

        // Children first: their selection reads the parents, which still carry the source project.
        await Set<JobOccurrenceLog>().Where(l => occurrenceIds.Contains(l.OccurrenceId)).ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, target), cancellationToken);
        await Set<FailedOccurrence>().Where(f => occurrenceIds.Contains(f.OccurrenceId)).ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, target), cancellationToken);
        await Set<AiUsage>().Where(u => (u.OccurrenceId != null && occurrenceIds.Contains(u.OccurrenceId.Value)) || (u.WorkflowId != null && workflowIds.Contains(u.WorkflowId.Value)))
                            .ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, target), cancellationToken);
        // Files follow their execution or run. Their refs keep the old project slug, which is informational: a ref is
        // resolved by its file id within the caller's project.
        await Set<StoredFile>().Where(f => (f.OccurrenceId != null && occurrenceIds.Contains(f.OccurrenceId.Value)) || (f.WorkflowRunId != null && runIds.Contains(f.WorkflowRunId.Value)))
                               .ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, target), cancellationToken);
        await Set<JobOccurrence>().Where(o => occurrenceIds.Contains(o.Id)).ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, target), cancellationToken);

        await Set<WorkflowAgentDecision>().Where(d => stepRunIds.Contains(d.StepRunId)).ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, target), cancellationToken);
        await Set<WorkflowPayload>().Where(p => runIds.Contains(p.RunId)).ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, target), cancellationToken);
        await Set<WorkflowStepRun>().Where(s => runIds.Contains(s.RunId)).ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, target), cancellationToken);
        await Set<WorkflowRun>().Where(r => workflowIds.Contains(r.WorkflowId)).ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, target), cancellationToken);
        await Set<WorkflowTrigger>().Where(t => workflowIds.Contains(t.WorkflowId)).ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, target), cancellationToken);
        await Set<AiBudget>().Where(b => b.WorkflowId != null && workflowIds.Contains(b.WorkflowId.Value)).ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, target), cancellationToken);
        await Set<Workflow>().Where(w => workflowIds.Contains(w.Id)).ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, target), cancellationToken);

        await Set<ScheduledJob>().Where(j => jobIds.Contains(j.Id)).ExecuteUpdateAsync(s => s.SetProperty(e => e.ProjectId, target), cancellationToken);

        // Calendars are referenced by id: point the moved jobs at the target's.
        if (calendarMap.Count > 0)
        {
            var jobs = await dbContext.ScheduledJobs.IgnoreQueryFilters(_projectFilter)
                                                    .AsTracking()
                                                    .Where(j => jobIds.Contains(j.Id))
                                                    .ToListAsync(cancellationToken);

            foreach (var job in jobs.Where(j => j.ExclusionCalendarIds?.Count > 0))
                job.ExclusionCalendarIds = [.. job.ExclusionCalendarIds.Select(id => calendarMap.GetValueOrDefault(id, id))];

            await dbContext.SaveChangesAsync(cancellationToken);
        }
    }

    private IQueryable<T> Set<T>() where T : class => dbContext.Set<T>().IgnoreQueryFilters(_projectFilter);

    #endregion

    #region Delete

    /// <inheritdoc/>
    public async Task DeleteProjectAsync(int projectId, CancellationToken cancellationToken = default)
    {
        if (projectId == ProjectDefaults.DefaultProjectId)
            throw new InvalidOperationException("The Default project cannot be deleted.");

        using var systemScope = projectContext.EnterSystemScope();

        var jobIds = await All<ScheduledJob>().Where(j => j.ProjectId == projectId).Select(j => j.Id).ToListAsync(cancellationToken);

        var strategy = dbContext.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

            var workflowIds = All<Workflow>().Where(w => w.ProjectId == projectId).Select(w => w.Id);
            var runIds = All<WorkflowRun>().Where(r => workflowIds.Contains(r.WorkflowId)).Select(r => r.Id);
            var occurrenceIds = All<JobOccurrence>().Where(o => jobIds.Contains(o.JobId) || (o.WorkflowRunId != null && runIds.Contains(o.WorkflowRunId.Value))).Select(o => o.Id);

            await Set<JobOccurrenceLog>().Where(l => occurrenceIds.Contains(l.OccurrenceId)).ExecuteDeleteAsync(cancellationToken);
            await Set<FailedOccurrence>().Where(f => occurrenceIds.Contains(f.OccurrenceId) || jobIds.Contains(f.JobId)).ExecuteDeleteAsync(cancellationToken);
            await Set<AiUsage>().Where(u => u.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<JobOccurrence>().Where(o => occurrenceIds.Contains(o.Id)).ExecuteDeleteAsync(cancellationToken);

            await Set<WorkflowAgentDecision>().Where(d => d.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<WorkflowPayload>().Where(p => runIds.Contains(p.RunId)).ExecuteDeleteAsync(cancellationToken);
            await dbContext.WorkflowApprovalTokens.Where(t => Set<WorkflowStepRun>().Where(s => runIds.Contains(s.RunId)).Select(s => s.Id).Contains(t.ApprovalId)).ExecuteDeleteAsync(cancellationToken);
            await Set<WorkflowStepRun>().Where(s => runIds.Contains(s.RunId)).ExecuteDeleteAsync(cancellationToken);
            await Set<WorkflowRun>().Where(r => workflowIds.Contains(r.WorkflowId)).ExecuteDeleteAsync(cancellationToken);
            await Set<WorkflowTrigger>().Where(t => t.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<AiBudget>().Where(b => b.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<ImportedItem>().Where(i => i.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<KvEntry>().Where(e => e.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            // Documents and chunks go with their bases (cascade).
            await Set<KnowledgeBase>().Where(b => b.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<AgentMemoryMessage>().Where(m => m.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<GitSyncConnection>().Where(c => c.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            // Files are expired rather than deleted: the file retention service removes the rows with their stored objects.
            await Set<StoredFile>().Where(f => f.ProjectId == projectId).ExecuteUpdateAsync(s => s.SetProperty(f => f.ExpiresAt, DateTime.UtcNow), cancellationToken);
            await Set<Workflow>().Where(w => w.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<ScheduledJob>().Where(j => j.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);

            await Set<AiEvalRun>().Where(r => r.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<AiEvalDataset>().Where(d => d.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<AiConversationMessage>().Where(m => m.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<AiConversation>().Where(c => c.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<AiMemory>().Where(m => m.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<AgentProposal>().Where(m => m.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<AgentTask>().Where(m => m.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<AgentWatch>().Where(m => m.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<AgentSetting>().Where(m => m.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<AiConnection>().Where(c => c.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<ConnectorConnection>().Where(c => c.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<Connector>().Where(c => c.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<ProjectSecret>().Where(s => s.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<ExclusionCalendar>().Where(c => c.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await Set<MetricReport>().Where(r => r.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await dbContext.NotificationChannels.IgnoreQueryFilters().Where(c => c.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);

            var apiKeyIds = dbContext.ApiKeys.IgnoreQueryFilters().Where(k => k.ProjectId == projectId).Select(k => k.Id);

            await dbContext.ApiKeyPermissionRelations.Where(r => apiKeyIds.Contains(r.FulowApiKeyId)).ExecuteDeleteAsync(cancellationToken);
            await dbContext.ApiKeys.IgnoreQueryFilters().Where(k => k.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);

            await dbContext.ActivityLogs.IgnoreQueryFilters().Where(a => a.ProjectId == projectId).ExecuteUpdateAsync(s => s.SetProperty(a => a.ProjectId, (int?)null), cancellationToken);
            await dbContext.ProjectMemberships.Where(m => m.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
            await dbContext.Projects.Where(p => p.Id == projectId).ExecuteDeleteAsync(cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        });

        if (jobIds.Count > 0)
        {
            try
            {
                await schedulerStore.RemoveFromScheduledSetBulkAsync(jobIds, cancellationToken);
                await schedulerStore.RemoveCachedJobsBulkAsync(jobIds, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "The jobs of deleted project {ProjectId} could not be removed from the schedule; the dispatcher drops them when they come due.", projectId);
            }
        }
    }

    #endregion
}
