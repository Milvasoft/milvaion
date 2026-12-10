using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Features.Workflows;
using Milvaion.Application.Features.Workflows.WorkflowTriggers;
using Milvaion.Application.Importing;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Utils.Constants;
using Milvaion.Application.Utils.Scheduling;
using Milvaion.Application.Workflows;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Importing;

/// <summary>
/// Default <see cref="IImportStore"/>: reads the current project through the project filter of the context, and writes
/// every selected item in one transaction.
/// </summary>
public sealed class ImportStore(MilvaionDbContext dbContext,
                                IWorkerStore workerStore,
                                ISchedulerStore schedulerStore,
                                IHttpContextAccessor httpContextAccessor,
                                ILogger<ImportStore> logger) : IImportStore
{
    private const string _jobKind = nameof(ImportItemKind.Job);
    private const string _stepJobKind = "StepJob";
    private const string _workflowKind = nameof(ImportItemKind.Workflow);

    /// <inheritdoc/>
    public async Task<ImportEnvironment> LoadEnvironmentAsync(ImportSource source, CancellationToken cancellationToken = default)
    {
        var sourceName = ImportNames.SourceName(source);
        var workers = await workerStore.GetAllWorkersAsync(cancellationToken);

        var records = await dbContext.ImportedItems.AsNoTracking().Where(i => i.Source == sourceName).ToListAsync(cancellationToken);
        var jobIds = records.Where(r => r.Kind != _workflowKind).Select(r => r.EntityId).ToList();
        var workflowIds = records.Where(r => r.Kind == _workflowKind).Select(r => r.EntityId).ToList();

        var jobVersions = await dbContext.ScheduledJobs.AsNoTracking().Where(j => jobIds.Contains(j.Id)).Select(j => new { j.Id, j.Version }).ToDictionaryAsync(j => j.Id, j => j.Version, cancellationToken);
        var workflowVersions = await dbContext.Workflows.AsNoTracking().Where(w => workflowIds.Contains(w.Id)).Select(w => new { w.Id, w.Version }).ToDictionaryAsync(w => w.Id, w => w.Version, cancellationToken);

        ImportedItemInfo Info(ImportedItem record)
        {
            var versions = record.Kind == _workflowKind ? workflowVersions : jobVersions;
            var exists = versions.TryGetValue(record.EntityId, out var version);

            return new ImportedItemInfo(record.Source, record.Kind, record.OriginalId, record.EntityId, record.ContentHash, exists, exists && version != record.EntityVersion);
        }

        return new ImportEnvironment
        {
            Workers = [.. workers.Where(w => w.Metadata?.IsExternal != true).Select(w => new ImportWorkerInfo(w.WorkerId, w.Status == WorkerStatus.Active, w.JobNames ?? []))],
            AiConnections = [.. (await dbContext.AiConnections.AsNoTracking().Where(c => c.IsEnabled).OrderBy(c => c.Name).Select(c => new { c.Name, c.Provider }).ToListAsync(cancellationToken)).Select(c => (c.Name, c.Provider.ToString()))],
            ConnectorConnections = [.. (await dbContext.ConnectorConnections.AsNoTracking().Where(c => c.IsEnabled).OrderBy(c => c.Name).Select(c => new { c.ConnectorKey, c.Name }).ToListAsync(cancellationToken)).Select(c => (c.ConnectorKey, c.Name))],
            ProjectConnectors = new HashSet<string>(await dbContext.Connectors.AsNoTracking().Select(c => c.Key).Distinct().ToListAsync(cancellationToken), StringComparer.OrdinalIgnoreCase),
            SecretNames = new HashSet<string>(await dbContext.Secrets.AsNoTracking().Select(s => s.Name).ToListAsync(cancellationToken), StringComparer.OrdinalIgnoreCase),
            Imported = [.. records.Select(Info)],
        };
    }

    /// <inheritdoc/>
    public async Task<List<ImportedItemDto>> ListAsync(string source, CancellationToken cancellationToken = default)
    {
        var query = dbContext.ImportedItems.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(source))
            query = query.Where(i => i.Source == source);

        return await query.OrderByDescending(i => i.ImportedAt)
                          .Take(1000)
                          .Select(i => new ImportedItemDto
                          {
                              Source = i.Source,
                              Kind = i.Kind,
                              OriginalId = i.OriginalId,
                              EntityId = i.EntityId,
                              Name = i.Name,
                              Status = i.Status,
                              ImportedAt = i.ImportedAt,
                              ImportedBy = i.LastModifierUserName ?? i.CreatorUserName,
                          })
                          .ToListAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<ImportReport> ApplyAsync(ImportPlan plan, IReadOnlyCollection<string> keys, CancellationToken cancellationToken = default)
    {
        var ordered = Order(plan, keys);
        ApplyRun run = null;

        var strategy = dbContext.Database.CreateExecutionStrategy();

        await strategy.ExecuteAsync(async () =>
        {
            // A retried attempt starts over.
            dbContext.ChangeTracker.Clear();
            run = new ApplyRun(plan, await WorkersAsync(cancellationToken), UserName());

            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

            // The context does not track by default; what apply changes has to be tracked.
            run.Records = await dbContext.ImportedItems.AsTracking().Where(i => i.Source == run.SourceName).ToListAsync(cancellationToken);

            foreach (var item in ordered)
                await ApplyItemAsync(run, item, cancellationToken);

            await ConfigureEventTriggersAsync(run, cancellationToken);

            await dbContext.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });

        await ScheduleAsync(run, cancellationToken);

        run.Report.Secrets = [.. plan.Secrets.Where(s => s.Items.Any(i => run.Report.Items.Any(r => r.Key == i && r.EntityId != null)))];
        run.Report.Summary = new ImportPlanSummary
        {
            Converted = run.Report.Items.Count(i => i.Status == ImportItemStatus.Converted && i.EntityId != null),
            NeedsAttention = run.Report.Items.Count(i => i.Status == ImportItemStatus.NeedsAttention && i.EntityId != null),
            Unsupported = run.Report.Items.Count(i => i.EntityId == null),
            Updates = run.Report.Items.Count(i => i.Result == "Updated"),
            Unchanged = run.Report.Items.Count(i => i.Result is "Unchanged" or "Changed in Milvaion, left as it is"),
        };

        return run.Report;
    }

    #region Apply

    private sealed class ApplyRun(ImportPlan plan, Dictionary<string, Dictionary<string, string>> routing, string user)
    {
        public ImportPlan Plan { get; } = plan;
        public string SourceName { get; } = ImportNames.SourceName(plan.Source);
        public Dictionary<string, Dictionary<string, string>> Routing { get; } = routing;
        public string User { get; } = user;
        public DateTime Now { get; } = DateTime.UtcNow;
        public List<ImportedItem> Records { get; set; } = [];
        public Dictionary<string, Guid> Workflows { get; } = new(StringComparer.Ordinal);
        public List<ScheduledJob> Jobs { get; } = [];
        public ImportReport Report { get; } = new() { Source = plan.Source };

        /// <summary>Event triggers, set up once every workflow of the apply exists: a flow trigger may watch a later one.</summary>
        public List<(WorkflowTrigger Trigger, ImportTriggerSpec Spec, Guid? JobId, ImportReportItem Row)> EventTriggers { get; } = [];
    }

    /// <summary>
    /// The selected items and the items they depend on: jobs first, then workflows after the workflows they run.
    /// </summary>
    private static List<ImportPlanItem> Order(ImportPlan plan, IReadOnlyCollection<string> keys)
    {
        var byKey = plan.Items.GroupBy(i => i.Key).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var ordered = new List<ImportPlanItem>();
        var visiting = new HashSet<string>(StringComparer.Ordinal);

        void Visit(string key)
        {
            if (!byKey.TryGetValue(key, out var item) || ordered.Contains(item) || !visiting.Add(key))
                return;

            foreach (var dependency in item.DependsOn)
                Visit(dependency);

            ordered.Add(item);
        }

        var wanted = keys is { Count: > 0 } ? keys : [.. plan.Items.Select(i => i.Key)];

        foreach (var key in wanted.Where(byKey.ContainsKey).OrderBy(k => byKey[k].Kind == ImportItemKind.Workflow))
            Visit(key);

        return ordered;
    }

    private async Task ApplyItemAsync(ApplyRun run, ImportPlanItem item, CancellationToken cancellationToken)
    {
        var row = new ImportReportItem { Key = item.Key, Name = item.Name, Kind = item.Kind, Status = item.Status, Notes = [.. item.Notes.Where(n => n.Level != ImportNoteLevel.Info)] };

        run.Report.Items.Add(row);

        if (item.Status == ImportItemStatus.Unsupported || item.Job == null && item.Workflow == null)
        {
            row.Result = "Not created";
            return;
        }

        if (item.Job != null)
        {
            var (job, result) = await ApplyJobAsync(run, item.Job, _jobKind, item.ContentHash, item.Status, cancellationToken);

            row.EntityId = job?.Id;
            row.IsActive = job?.IsActive ?? false;
            row.Result = result;

            return;
        }

        var (workflow, workflowResult) = await ApplyWorkflowAsync(run, item.Workflow, item.ContentHash, item.Status, row, cancellationToken);

        row.EntityId = workflow?.Id;
        row.IsActive = workflow?.IsActive ?? false;
        row.Result = workflowResult;
    }

    private ImportedItem Record(ApplyRun run, string kind, string originalId) => run.Records.FirstOrDefault(r => r.Kind == kind && r.OriginalId == originalId);

    private async Task<(ScheduledJob Job, string Result)> ApplyJobAsync(ApplyRun run, ImportJobSpec spec, string kind, string hash, ImportItemStatus status, CancellationToken cancellationToken)
    {
        hash ??= ImportNames.Hash(spec);

        var record = Record(run, kind, spec.OriginalId);
        var job = record == null ? null : await dbContext.ScheduledJobs.AsTracking().FirstOrDefaultAsync(j => j.Id == record.EntityId, cancellationToken);

        if (job != null)
        {
            if (job.Version != record.EntityVersion)
                return (job, "Changed in Milvaion, left as it is");

            if (record.ContentHash == hash)
                return (job, "Unchanged");
        }

        var created = job == null;

        if (created)
        {
            job = new ScheduledJob { Id = Guid.CreateVersion7(), CreationDate = run.Now, CreatorUserName = run.User, Version = 1 };
            dbContext.ScheduledJobs.Add(job);
        }
        else
        {
            var definitionChanged = job.JobData != JobData(spec) || job.JobNameInWorker != spec.JobName || job.WorkerId != spec.WorkerId;

            if (definitionChanged)
            {
                job.JobVersions = ImportNames.AppendJobVersion(job.JobVersions, job);
                job.Version++;
            }

            job.LastModificationDate = run.Now;
            job.LastModifierUserName = run.User;
        }

        // Switching on a job the user switched on is theirs to undo; the import only switches off what its source had off.
        var keepOn = !created && job.IsActive && status == ImportItemStatus.NeedsAttention;

        job.DisplayName = spec.DisplayName;
        job.Description = spec.Description;
        job.Tags = string.Join(',', spec.Tags.Distinct());
        job.JobData = JobData(spec);
        job.CronExpression = spec.Cron;
        job.TimeZoneId = spec.TimeZoneId ?? ScheduledJob.DefaultTimeZoneId;
        job.IsActive = spec.IsActive || keepOn;
        job.ConcurrentExecutionPolicy = spec.ConcurrencyPolicy;
        job.MissedRunPolicy = spec.MissedRunPolicy;
        job.WorkerId = spec.WorkerId;
        job.JobNameInWorker = spec.JobName;
        job.RoutingPattern = run.Routing.GetValueOrDefault(spec.WorkerId ?? string.Empty)?.GetValueOrDefault(spec.JobName) ?? job.RoutingPattern;
        job.ExecutionTimeoutSeconds = spec.ExecutionTimeoutSeconds;
        job.AutoDisableSettings ??= new();

        if (spec.Cron != null)
        {
            job.ExecuteAt = ZonedCron.GetNextOccurrence(spec.Cron, run.Now, job.TimeZoneId) ?? run.Now;
            job.CompletedAt = null;
        }
        else if (spec.ExecuteAt is { } at && at > run.Now)
        {
            job.ExecuteAt = at;
            job.CompletedAt = null;
        }
        else
        {
            // Runs only as a workflow step or when triggered: a one-time job that has already run.
            job.ExecuteAt = run.Now;
            job.CompletedAt = run.Now;
        }

        if (record == null)
        {
            record = new ImportedItem { Id = Guid.CreateVersion7(), Source = run.SourceName, Kind = kind, OriginalId = spec.OriginalId, CreationDate = run.Now, CreatorUserName = run.User };
            dbContext.ImportedItems.Add(record);
            run.Records.Add(record);
        }
        else
        {
            record.LastModificationDate = run.Now;
            record.LastModifierUserName = run.User;
        }

        record.EntityId = job.Id;
        record.EntityVersion = job.Version;
        record.ContentHash = hash;
        record.Name = ImportParsing.Shorten(spec.DisplayName, 300);
        record.Status = status.ToString();
        record.ImportedAt = run.Now;

        run.Jobs.Add(job);

        return (job, created ? "Created" : "Updated");
    }

    private static string JobData(ImportJobSpec spec) => spec.JobData?.ToJsonString() ?? "{}";

    private async Task<(Workflow Workflow, string Result)> ApplyWorkflowAsync(ApplyRun run, ImportWorkflowSpec spec, string hash, ImportItemStatus status, ImportReportItem row, CancellationToken cancellationToken)
    {
        hash ??= ImportNames.Hash(spec);

        var record = Record(run, _workflowKind, spec.OriginalId);
        var workflow = record == null ? null : await dbContext.Workflows.AsTracking().FirstOrDefaultAsync(w => w.Id == record.EntityId, cancellationToken);

        if (workflow != null)
        {
            run.Workflows[spec.OriginalId] = workflow.Id;

            if (workflow.Version != record.EntityVersion)
                return (workflow, "Changed in Milvaion, left as it is");

            if (record.ContentHash == hash)
                return (workflow, "Unchanged");
        }

        foreach (var child in spec.Children)
        {
            var (childWorkflow, _) = await ApplyWorkflowAsync(run, child, null, ImportWorkflows.NeedsAttention(child) ? ImportItemStatus.NeedsAttention : ImportItemStatus.Converted, row, cancellationToken);

            run.Workflows[child.OriginalId] = childWorkflow.Id;
        }

        var jobIds = new Dictionary<string, Guid>(StringComparer.Ordinal);

        foreach (var jobSpec in spec.Jobs)
        {
            var (job, _) = await ApplyJobAsync(run, jobSpec, _stepJobKind, null, status, cancellationToken);
            jobIds[jobSpec.Ref] = job.Id;
        }

        // A sub-workflow of the same source imported before, but not in this apply.
        foreach (var reference in spec.Steps.Select(s => s.Config?["workflowRef"]?.Text()).Where(r => r != null && !run.Workflows.ContainsKey(r)))
        {
            var earlier = Record(run, _workflowKind, reference);

            if (earlier != null && await dbContext.Workflows.AnyAsync(w => w.Id == earlier.EntityId, cancellationToken))
                run.Workflows[reference] = earlier.EntityId;
            else
                throw ImportMessages.Error(ImportMessages.MissingDependency, spec.Name, reference);
        }

        var command = ImportWorkflows.ToCommand(spec, r => jobIds[r], r => run.Workflows[r]);
        var stepIds = command.Steps.ToDictionary(s => s.TempId, s => workflow?.Definition?.Steps.FirstOrDefault(old => old.Key == s.Key)?.Id ?? Guid.CreateVersion7(), StringComparer.Ordinal);
        var definition = WorkflowDefinitionBuilder.Build(command.Steps, command.Edges, stepIds, command.InputSchema, command.Notes);
        var created = workflow == null;

        if (created)
        {
            workflow = new Workflow { Id = Guid.CreateVersion7(), CreationDate = run.Now, CreatorUserName = run.User, Version = 1 };
            dbContext.Workflows.Add(workflow);
        }
        else
        {
            if (!WorkflowDefinitionBuilder.AreEqual(workflow.Definition, definition))
            {
                var previousJobIds = workflow.Definition.Steps.Where(s => s.JobId.HasValue).Select(s => s.JobId.Value).ToList();
                var previousJobs = await dbContext.ScheduledJobs.AsNoTracking().Where(j => previousJobIds.Contains(j.Id)).Select(j => new ScheduledJob { Id = j.Id, DisplayName = j.DisplayName, Version = j.Version }).ToListAsync(cancellationToken);

                WorkflowVersioning.AddVersion(workflow, WorkflowVersioning.CreateSnapshot(workflow), previousJobs);
            }

            workflow.LastModificationDate = run.Now;
            workflow.LastModifierUserName = run.User;
        }

        var keepOn = !created && workflow.IsActive && status == ImportItemStatus.NeedsAttention;

        workflow.Name = command.Name;
        workflow.Description = ImportParsing.Shorten(command.Description, 2000);
        workflow.Tags = ImportParsing.Shorten(command.Tags, 500);
        workflow.IsActive = spec.IsActive || keepOn;
        workflow.CronExpression = command.CronExpression;
        workflow.TimeZoneId = command.TimeZoneId ?? ScheduledJob.DefaultTimeZoneId;
        workflow.OverlapPolicy = command.OverlapPolicy;
        workflow.ScheduleInput = command.ScheduleInput?.ToJsonString();
        workflow.Definition = definition;
        workflow.DraftDefinition = null;

        // Jobs that became inline steps belong to the workflow: hidden from the job list, never on the schedule.
        foreach (var step in definition.Steps.Where(s => WorkflowInlineTasks.IsInline(s) && s.JobId.HasValue))
        {
            if (run.Jobs.Find(j => j.Id == step.JobId.Value) is not { } ownedJob)
                continue;

            ownedJob.OwnerWorkflowId = workflow.Id;
            ownedJob.OwnerStepId = step.Id;
            ownedJob.IsActive = false;
            ownedJob.CronExpression = null;
            ownedJob.Tags = Milvaion.Application.Features.Workflows.InlineTasks.WorkflowInlineJobs.Tag;
        }

        // EF does not see changes inside the JSON column of a tracked entity unless told.
        if (!created)
            dbContext.Entry(workflow).Property(w => w.Definition).IsModified = true;

        await AddTriggersAsync(run, workflow, spec, jobIds, row, cancellationToken);

        if (record == null)
        {
            record = new ImportedItem { Id = Guid.CreateVersion7(), Source = run.SourceName, Kind = _workflowKind, OriginalId = spec.OriginalId, CreationDate = run.Now, CreatorUserName = run.User };
            dbContext.ImportedItems.Add(record);
            run.Records.Add(record);
        }
        else
        {
            record.LastModificationDate = run.Now;
            record.LastModifierUserName = run.User;
        }

        record.EntityId = workflow.Id;
        record.EntityVersion = workflow.Version;
        record.ContentHash = hash;
        record.Name = ImportParsing.Shorten(spec.Name, 300);
        record.Status = status.ToString();
        record.ImportedAt = run.Now;

        run.Workflows[spec.OriginalId] = workflow.Id;

        return (workflow, created ? "Created" : "Updated");
    }

    private async Task AddTriggersAsync(ApplyRun run, Workflow workflow, ImportWorkflowSpec spec, Dictionary<string, Guid> jobIds, ImportReportItem row, CancellationToken cancellationToken)
    {
        if (spec.Triggers.Count == 0)
            return;

        var existing = await dbContext.WorkflowTriggers.Where(t => t.WorkflowId == workflow.Id).Select(t => t.Name).ToListAsync(cancellationToken);

        foreach (var trigger in spec.Triggers.Where(t => !existing.Contains(t.Name)))
        {
            if (trigger.Kind != WorkflowTriggerKind.Webhook)
            {
                // Off until its settings are checked, once every workflow of the apply exists.
                var eventTrigger = new WorkflowTrigger
                {
                    Id = Guid.CreateVersion7(),
                    WorkflowId = workflow.Id,
                    Name = trigger.Name,
                    Kind = trigger.Kind,
                    IsEnabled = false,
                    Config = trigger.Config?.ToJsonString() ?? "{}",
                    RateLimitPerMinute = 60,
                    CreationDate = run.Now,
                    CreatorUserName = run.User,
                };

                dbContext.WorkflowTriggers.Add(eventTrigger);
                run.EventTriggers.Add((eventTrigger, trigger, trigger.JobRef != null && jobIds.TryGetValue(trigger.JobRef, out var jobId) ? jobId : null, row));

                continue;
            }

            var token = WorkflowTriggerToken.Create();

            dbContext.WorkflowTriggers.Add(new WorkflowTrigger
            {
                Id = Guid.CreateVersion7(),
                WorkflowId = workflow.Id,
                Name = trigger.Name,
                IsEnabled = true,
                TokenHash = WorkflowTriggerToken.Hash(token),
                SecretName = trigger.SecretName,
                RateLimitPerMinute = 60,
                CreationDate = run.Now,
                CreatorUserName = run.User,
            });

            run.Report.TriggerTokens.Add(new ImportTriggerToken(workflow.Name, trigger.Name, WorkflowTriggerToken.GetPath(token)));
        }
    }

    /// <summary>
    /// Fills in the workflow a flow trigger watches and checks the settings of every event trigger of the apply. A trigger
    /// is switched on only when nothing is left to do: secrets, stand-in hosts and an unknown workflow keep it off.
    /// </summary>
    private async Task ConfigureEventTriggersAsync(ApplyRun run, CancellationToken cancellationToken)
    {
        foreach (var (trigger, spec, jobId, row) in run.EventTriggers)
        {
            var problems = new List<string>();
            Guid? sourceId = null;

            if (spec.Kind == WorkflowTriggerKind.Flow && spec.SourceWorkflowRef is { } reference)
            {
                sourceId = await SourceWorkflowAsync(run, reference, cancellationToken);

                if (sourceId == null)
                    problems.Add($"The workflow '{reference}' it watches is not in Milvaion; import it, then pick it on the trigger.");
                else if (sourceId == trigger.WorkflowId)
                    problems.Add("It watched its own workflow, which cannot start itself.");
            }

            if (spec.Kind == WorkflowTriggerKind.Polling && spec.JobRef != null && jobId == null)
                problems.Add("The job it runs was not created; pick a job on the trigger.");

            if (problems.Count == 0)
            {
                var config = ImportTriggers.Resolve(spec, sourceId, jobId, out var errors);

                if (errors.Count == 0)
                {
                    EventTriggerRules.Apply(trigger, config);
                    trigger.IsEnabled = !spec.NeedsAttention;
                }
                else
                {
                    problems.AddRange(errors);
                }
            }

            if (problems.Count > 0)
                row.Notes.Add(new ImportNote(ImportNoteLevel.Attention, $"The trigger '{trigger.Name}' is created off: {string.Join(' ', problems)}"));
        }
    }

    private async Task<Guid?> SourceWorkflowAsync(ApplyRun run, string reference, CancellationToken cancellationToken)
    {
        if (run.Workflows.TryGetValue(reference, out var id))
            return id;

        // Imported before, from the same source.
        if (Record(run, _workflowKind, reference) is { } record && await dbContext.Workflows.AnyAsync(w => w.Id == record.EntityId, cancellationToken))
            return record.EntityId;

        var byName = await dbContext.Workflows.Where(w => w.Name == reference).Select(w => w.Id).Take(2).ToListAsync(cancellationToken);

        return byName.Count == 1 ? byName[0] : null;
    }

    private async Task<Dictionary<string, Dictionary<string, string>>> WorkersAsync(CancellationToken cancellationToken)
    {
        var workers = await workerStore.GetAllWorkersAsync(cancellationToken);

        return workers.GroupBy(w => w.WorkerId).ToDictionary(g => g.Key, g => g.First().RoutingPatterns ?? [], StringComparer.Ordinal);
    }

    private string UserName() => httpContextAccessor.HttpContext?.User?.Identity?.Name ?? GlobalConstant.SystemUsername;

    /// <summary>
    /// Puts the applied jobs on the schedule, or takes them off it. The database is already committed: a failure here is
    /// logged, and startup recovery schedules the jobs later.
    /// </summary>
    private async Task ScheduleAsync(ApplyRun run, CancellationToken cancellationToken)
    {
        foreach (var job in run.Jobs.DistinctBy(j => j.Id))
        {
            try
            {
                await schedulerStore.RemoveCachedJobAsync(job.Id, cancellationToken);

                if (job.IsActive && job.CompletedAt == null)
                {
                    await schedulerStore.AddToScheduledSetAsync(job.Id, job.ExecuteAt, cancellationToken);
                    await schedulerStore.CacheJobDetailsAsync(job, TimeSpan.FromHours(24), cancellationToken);
                }
                else
                {
                    await schedulerStore.RemoveFromScheduledSetAsync(job.Id, cancellationToken);
                }
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Imported job {JobId} could not be put on the schedule; it is scheduled at the next startup recovery.", job.Id);
            }
        }
    }

    #endregion
}
