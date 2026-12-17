using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Fulow.Application.Features.Apps;
using Fulow.Application.Features.Workflows;
using Fulow.Application.Features.Workflows.WorkflowTriggers;
using Fulow.Application.GitSync;
using Fulow.Application.Importing;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Coordination;
using Fulow.Application.Interfaces.Secrets;
using Fulow.Application.Utils.Constants;
using Fulow.Application.Utils.Scheduling;
using Fulow.Domain;
using Fulow.Domain.Enums;
using Fulow.Infrastructure.Persistence.Context;
using System.Text.RegularExpressions;

namespace Fulow.Infrastructure.Services.GitSync;

/// <summary>
/// Default <see cref="IGitSyncService"/>. Each operation works in a fresh shallow clone of the branch, deleted afterwards,
/// and inside the scope of the project it works on.
/// </summary>
public sealed partial class GitSyncService(FulowDbContext dbContext,
                                           IGitClient gitClient,
                                           IProjectContext projectContext,
                                           IProjectSecretProvider secretProvider,
                                           ISchedulerStore schedulerStore,
                                           ILogger<GitSyncService> logger,
                                           TimeProvider timeProvider = null,
                                           Application.Interfaces.Workflows.IEventTriggerResources triggerResources = null,
                                           ISecretCipher cipher = null) : IGitSyncService
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>Operation names stored in <see cref="GitSyncConnection.LastOperation"/>.</summary>
    public static class Operations
    {
        /// <summary>A plan made in the panel.</summary>
        public const string Plan = "Plan";

        /// <summary>A pull.</summary>
        public const string Pull = "Pull";

        /// <summary>A push.</summary>
        public const string Push = "Push";

        /// <summary>A scheduled check.</summary>
        public const string ScheduledSync = "ScheduledSync";
    }

    #region Connection

    /// <inheritdoc/>
    public async Task<GitSyncConnection> GetConnectionAsync(int projectId, CancellationToken cancellationToken = default)
    {
        using var scope = projectContext.EnterProjectScope(projectId);

        return await dbContext.GitSyncConnections.AsNoTracking().FirstOrDefaultAsync(c => c.ProjectId == projectId, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<GitSyncConnection> SaveConnectionAsync(int projectId, GitSyncConnectionDto settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var url = NormalizeUrl(settings.RepositoryUrl);
        var branch = NormalizeBranch(settings.Branch);
        var path = GitOpsWorkspace.NormalizeFolder(settings.Path);
        var secretName = settings.AuthKind == GitAuthKind.None ? null : settings.SecretName?.Trim();

        if (settings.AuthKind != GitAuthKind.None && string.IsNullOrWhiteSpace(secretName))
            throw new ArgumentException("SecretName: Choose the project secret with the token or the SSH key.");

        if (settings.AuthKind == GitAuthKind.Token && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("RepositoryUrl: A token signs in over https; use the https URL of the repository.");

        if (settings.AuthKind == GitAuthKind.SshKey && url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("RepositoryUrl: An SSH key signs in over ssh; use the ssh URL (git@host:owner/repo.git).");

        if (settings.ScheduledSyncIntervalMinutes is < 5 or > 10080)
            throw new ArgumentException("ScheduledSyncIntervalMinutes: Use 5 to 10080 minutes.");

        using var scope = projectContext.EnterProjectScope(projectId);

        if (secretName != null && string.IsNullOrEmpty(await secretProvider.GetSecretAsync(secretName, projectId, cancellationToken)))
            throw new ArgumentException($"SecretName: The project has no secret named '{secretName}'.");

        var connection = await dbContext.GitSyncConnections.AsTracking().FirstOrDefaultAsync(c => c.ProjectId == projectId, cancellationToken);
        var now = Now;

        if (connection == null)
        {
            connection = new GitSyncConnection { ProjectId = projectId, CreationDate = now, SyncState = [] };
            dbContext.GitSyncConnections.Add(connection);
        }
        else
        {
            connection.LastModificationDate = now;
        }

        // Another repository, branch or folder: what was known of the last one says nothing about it.
        if (connection.RepositoryUrl != url || connection.Branch != branch || connection.Path != path)
        {
            connection.SyncState = [];
            connection.LastCommit = null;
        }

        connection.RepositoryUrl = url;
        connection.Branch = branch;
        connection.Path = path;
        connection.AuthKind = settings.AuthKind;
        connection.SecretName = secretName;
        connection.TokenUserName = string.IsNullOrWhiteSpace(settings.TokenUserName) ? null : settings.TokenUserName.Trim();
        connection.ConflictPolicy = settings.ConflictPolicy;
        connection.AllowDeletes = settings.AllowDeletes;
        connection.ScheduledSyncEnabled = settings.ScheduledSyncEnabled;
        connection.ScheduledSyncIntervalMinutes = settings.ScheduledSyncIntervalMinutes;
        connection.ScheduledSyncDryRun = settings.ScheduledSyncDryRun;
        connection.NextScheduledSyncAt = settings.ScheduledSyncEnabled ? now.AddMinutes(settings.ScheduledSyncIntervalMinutes) : null;

        await dbContext.SaveChangesAsync(cancellationToken);

        return connection;
    }

    /// <inheritdoc/>
    public async Task<bool> DeleteConnectionAsync(int projectId, CancellationToken cancellationToken = default)
    {
        using var scope = projectContext.EnterProjectScope(projectId);

        return await dbContext.GitSyncConnections.Where(c => c.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken) > 0;
    }

    #endregion

    #region Pull

    /// <inheritdoc/>
    public async Task<GitSyncPlan> PlanPullAsync(int projectId, CancellationToken cancellationToken = default)
    {
        using var scope = projectContext.EnterProjectScope(projectId);

        var connection = await RequireConnectionAsync(projectId, cancellationToken);

        try
        {
            var (plan, _) = await PlanAsync(connection, cancellationToken);

            await RecordAsync(connection, Operations.Plan, "Succeeded", Describe(plan), null, cancellationToken);

            return plan;
        }
        catch (GitOperationException ex)
        {
            await RecordAsync(connection, Operations.Plan, "Failed", ex.Message, null, cancellationToken);
            throw;
        }
    }

    /// <inheritdoc/>
    public async Task<GitPullResult> PullAsync(int projectId, string expectedCommit, IReadOnlyCollection<string> keys, string userName, CancellationToken cancellationToken = default)
    {
        using var scope = projectContext.EnterProjectScope(projectId);

        var connection = await RequireConnectionAsync(projectId, cancellationToken);

        try
        {
            var result = await PullCoreAsync(connection, expectedCommit, keys, userName ?? GlobalConstant.SystemUsername, Operations.Pull, cancellationToken);

            return result;
        }
        catch (GitOperationException ex)
        {
            await RecordAsync(connection, Operations.Pull, "Failed", ex.Message, null, cancellationToken);
            throw;
        }
    }

    private async Task<GitPullResult> PullCoreAsync(GitSyncConnection connection, string expectedCommit, IReadOnlyCollection<string> keys, string userName, string operation, CancellationToken cancellationToken)
    {
        var (plan, _) = await PlanAsync(connection, cancellationToken);

        if (!string.IsNullOrWhiteSpace(expectedCommit) && !string.Equals(expectedCommit, plan.Commit, StringComparison.OrdinalIgnoreCase))
            throw new GitOperationException($"The branch moved to {Short(plan.Commit)} since the plan of {Short(expectedCommit)}. Plan again and review the changes.");

        var items = GitOpsPlanner.ItemsToApply(plan, keys);
        var result = new GitPullResult { Commit = plan.Commit };
        var applied = new List<GitSyncPlanItem>();
        var scheduled = new List<ScheduledJob>();
        var removed = new List<Guid>();
        var now = Now;

        foreach (var item in items)
        {
            try
            {
                switch (item.Action)
                {
                    case GitSyncAction.Delete:
                        await DeleteAsync(connection.ProjectId, item, removed, cancellationToken);
                        result.Deleted++;
                        break;

                    default:
                        var created = item.Spec switch
                        {
                            GitJobSpec job => await ApplyJobAsync(connection.ProjectId, job, userName, now, scheduled, cancellationToken),
                            GitWorkflowSpec workflow => await ApplyWorkflowAsync(connection.ProjectId, workflow, userName, now, cancellationToken),
                            GitCalendarSpec calendar => await ApplyCalendarAsync(connection.ProjectId, calendar, userName, now, cancellationToken),
                            GitTriggerSpec trigger => await ApplyTriggerAsync(connection.ProjectId, trigger, userName, now, cancellationToken),
                            GitRateLimitSpec limit => await ApplyRateLimitAsync(connection.ProjectId, limit, userName, now, cancellationToken),
                            GitConcurrencyGroupSpec group => await ApplyConcurrencyGroupAsync(connection.ProjectId, group, userName, now, cancellationToken),
                            GitAppSpec app => await ApplyAppAsync(connection.ProjectId, app, userName, now, cancellationToken),
                            _ => throw new InvalidOperationException("The file could not be read."),
                        };

                        if (created)
                            result.Created++;
                        else
                            result.Updated++;

                        break;
                }

                // Each item on its own: one that cannot be applied leaves the others.
                await dbContext.SaveChangesAsync(cancellationToken);

                applied.Add(item);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FormatException or DbUpdateException)
            {
                dbContext.ChangeTracker.Clear();
                result.Failed.Add($"{item.Name} ({item.Path ?? item.Key}): {ex.GetBaseException().Message}");
            }
        }

        connection = await dbContext.GitSyncConnections.AsTracking().FirstAsync(c => c.Id == connection.Id, cancellationToken);
        connection.SyncState = GitOpsPlanner.StateAfterPull(plan, connection.SyncState, applied);
        connection.LastCommit = plan.Commit;

        if (applied.Count > 0)
            connection.LastSyncAt = now;

        var message = applied.Count == 0 && result.Failed.Count == 0
            ? "Nothing to pull."
            : $"Pulled {Short(plan.Commit)}: {result.Created} created, {result.Updated} updated, {result.Deleted} deleted{(result.Failed.Count > 0 ? $", {result.Failed.Count} failed: {string.Join("; ", result.Failed.Take(3))}" : string.Empty)}.";

        await RecordAsync(connection, operation, result.Failed.Count > 0 ? "Failed" : applied.Count == 0 ? "NothingToDo" : "Succeeded", message, connection, cancellationToken);

        await ScheduleAsync(scheduled, removed, cancellationToken);

        return result;
    }

    private async Task<(GitSyncPlan Plan, GitOpsSnapshot Project)> PlanAsync(GitSyncConnection connection, CancellationToken cancellationToken)
    {
        var remote = await RemoteAsync(connection, cancellationToken);

        using var workspace = await gitClient.CheckoutAsync(remote, cancellationToken);

        var repository = GitOpsFormat.Read(GitOpsWorkspace.ReadFiles(workspace.Directory, connection.Path));
        var project = await LoadProjectAsync(connection.ProjectId, cancellationToken);
        var plan = GitOpsPlanner.Plan(repository, project, connection.SyncState, connection.ConflictPolicy, connection.AllowDeletes);

        plan.Commit = workspace.Head;

        return (plan, project);
    }

    #endregion

    #region Push

    /// <inheritdoc/>
    public async Task<GitPushResult> PushAsync(int projectId, string message, bool force, string authorName, string authorEmail, CancellationToken cancellationToken = default)
    {
        using var scope = projectContext.EnterProjectScope(projectId);

        var connection = await RequireConnectionAsync(projectId, cancellationToken);

        try
        {
            var remote = await RemoteAsync(connection, cancellationToken);

            using var workspace = await gitClient.CheckoutAsync(remote, cancellationToken);

            var repository = GitOpsFormat.Read(GitOpsWorkspace.ReadFiles(workspace.Directory, connection.Path));
            var project = await LoadProjectAsync(projectId, cancellationToken);

            if (!force)
            {
                var plan = GitOpsPlanner.Plan(repository, project, connection.SyncState, connection.ConflictPolicy, connection.AllowDeletes);
                var blocked = GitOpsPlanner.UnpulledChanges(plan);

                if (blocked.Count > 0)
                {
                    await RecordAsync(connection, Operations.Push, "Failed", $"The repository has {blocked.Count} change(s) since the last sync. Pull them first, or push with force to overwrite them.", null, cancellationToken);

                    return new GitPushResult { Blocked = blocked };
                }
            }

            var files = GitOpsFormat.ToFiles(project);

            GitOpsWorkspace.WriteFiles(workspace.Directory, connection.Path, files);

            var commit = await gitClient.CommitAndPushAsync(workspace, remote, string.IsNullOrWhiteSpace(message) ? $"Update from Fulow by {authorName}" : message.Trim(), authorName, authorEmail, cancellationToken);
            var tracked = await dbContext.GitSyncConnections.AsTracking().FirstAsync(c => c.Id == connection.Id, cancellationToken);

            tracked.SyncState = GitOpsPlanner.StateAfterPush(project);
            tracked.LastCommit = commit ?? workspace.Head;

            if (commit != null)
                tracked.LastSyncAt = Now;

            await RecordAsync(tracked,
                              Operations.Push,
                              commit == null ? "NothingToDo" : "Succeeded",
                              commit == null ? "Nothing to push: the repository already has the project's state." : $"Pushed {Short(commit)}: {project.Items.Count} item(s).",
                              tracked,
                              cancellationToken);

            return new GitPushResult { Commit = commit, Files = files.Count, NothingToCommit = commit == null };
        }
        catch (GitOperationException ex)
        {
            dbContext.ChangeTracker.Clear();
            await RecordAsync(connection, Operations.Push, "Failed", ex.Message, null, cancellationToken);
            throw;
        }
    }

    #endregion

    #region Scheduled

    /// <inheritdoc/>
    public async Task<int> RunScheduledAsync(CancellationToken cancellationToken = default)
    {
        var now = Now;
        List<GitSyncConnection> due;

        using (projectContext.EnterSystemScope())
        {
            due = await dbContext.GitSyncConnections.AsNoTracking()
                                 .Where(c => c.ScheduledSyncEnabled && (c.NextScheduledSyncAt == null || c.NextScheduledSyncAt <= now))
                                 .OrderBy(c => c.NextScheduledSyncAt)
                                 .Take(20)
                                 .ToListAsync(cancellationToken);
        }

        foreach (var connection in due)
        {
            using var scope = projectContext.EnterProjectScope(connection.ProjectId);

            // Claimed first, so another API instance skips it and a failing repository is tried again at the next
            // interval rather than on every pass.
            var previous = connection.NextScheduledSyncAt;
            var claimed = await dbContext.GitSyncConnections.Where(c => c.Id == connection.Id && c.NextScheduledSyncAt == previous)
                                         .ExecuteUpdateAsync(s => s.SetProperty(c => c.NextScheduledSyncAt, now.AddMinutes(Math.Max(5, connection.ScheduledSyncIntervalMinutes))), cancellationToken);

            if (claimed == 0)
                continue;

            try
            {
                if (connection.ScheduledSyncDryRun)
                {
                    var (plan, _) = await PlanAsync(connection, cancellationToken);

                    await RecordAsync(connection, Operations.ScheduledSync, "Succeeded", $"Dry run: {Describe(plan)}", null, cancellationToken);
                }
                else
                {
                    await PullCoreAsync(connection, null, null, GlobalConstant.SystemUsername, Operations.ScheduledSync, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                dbContext.ChangeTracker.Clear();
                logger.LogWarning(ex, "Scheduled Git sync of project {ProjectId} failed.", connection.ProjectId);
                await RecordAsync(connection, Operations.ScheduledSync, "Failed", ex is GitOperationException ? ex.Message : "The scheduled sync failed; see the API log.", null, cancellationToken);
            }
        }

        return due.Count;
    }

    #endregion

    #region Apply

    private async Task<bool> ApplyJobAsync(int projectId, GitJobSpec spec, string user, DateTime now, List<ScheduledJob> scheduled, CancellationToken cancellationToken)
    {
        await CheckIdIsFreeAsync(dbContext.ScheduledJobs, spec.Id, projectId, "job", cancellationToken);

        var job = await dbContext.ScheduledJobs.AsTracking().FirstOrDefaultAsync(j => j.Id == spec.Id, cancellationToken);
        var created = job == null;
        var jobData = GitOpsFormat.DataText(spec.JobData) ?? "{}";

        if (created)
        {
            job = new ScheduledJob { Id = spec.Id, ProjectId = projectId, CreationDate = now, CreatorUserName = user, Version = 1 };
            dbContext.ScheduledJobs.Add(job);
        }
        else
        {
            if (job.IsExternal)
                throw new InvalidOperationException("It is an external job; its scheduler owns it.");

            if (job.JobData != jobData || job.JobNameInWorker != spec.JobName || job.WorkerId != spec.WorkerId)
            {
                job.JobVersions = ImportNames.AppendJobVersion(job.JobVersions, job);
                job.Version++;
            }

            job.LastModificationDate = now;
            job.LastModifierUserName = user;
        }

        if (!string.IsNullOrWhiteSpace(spec.Cron) && ZonedCron.GetNextOccurrence(spec.Cron, now, spec.TimeZoneId ?? ScheduledJob.DefaultTimeZoneId) == null)
            throw new FormatException($"'{spec.Cron}' is not a cron expression with a next run.");

        job.DisplayName = string.IsNullOrWhiteSpace(spec.DisplayName) ? spec.JobName : spec.DisplayName;
        job.Description = spec.Description;
        job.Tags = string.Join(',', (spec.Tags ?? []).Distinct());
        job.JobData = jobData;
        job.CronExpression = string.IsNullOrWhiteSpace(spec.Cron) ? null : spec.Cron;
        job.TimeZoneId = spec.TimeZoneId ?? ScheduledJob.DefaultTimeZoneId;
        job.IsActive = spec.IsActive;
        job.Priority = spec.Priority;
        job.ConcurrentExecutionPolicy = spec.ConcurrencyPolicy;
        job.MissedRunPolicy = spec.MissedRunPolicy;
        job.MaxCatchUpRuns = spec.MaxCatchUpRuns;
        job.WorkerId = spec.WorkerId;
        job.JobNameInWorker = spec.JobName;
        job.ExecutionTimeoutSeconds = spec.ExecutionTimeoutSeconds;
        job.ZombieTimeoutMinutes = spec.ZombieTimeoutMinutes;
        job.MaxWorkerRetries = spec.MaxWorkerRetries;
        job.ExclusionCalendarIds = [.. spec.CalendarIds ?? []];
        job.AutoDisableSettings = spec.AutoDisable ?? job.AutoDisableSettings ?? new();
        job.OwnerWorkflowId = spec.OwnerWorkflowId;
        job.OwnerStepId = spec.OwnerStepId;
        job.ConcurrencyKey = string.IsNullOrWhiteSpace(spec.ConcurrencyKey) ? null : spec.ConcurrencyKey;
        job.MaxConcurrentRuns = spec.MaxConcurrentRuns;
        job.ConcurrencyGroup = string.IsNullOrWhiteSpace(spec.ConcurrencyGroup) ? null : spec.ConcurrencyGroup.Trim();
        job.RateLimits = [.. (spec.RateLimits ?? []).Where(u => u != null)];

        if (job.MaxConcurrentRuns is < 1)
            throw new FormatException("maxConcurrentRuns is at least 1.");

        if (job.RateLimits.Any(u => string.IsNullOrWhiteSpace(u.Name) || u.Units < 1))
            throw new FormatException("Each of rateLimits needs a name and at least 1 unit.");

        if (job.OwnerWorkflowId != null)
        {
            job.IsActive = false;
            job.CronExpression = null;
        }

        if (job.CronExpression != null)
        {
            job.ExecuteAt = ZonedCron.GetNextOccurrence(job.CronExpression, now, job.TimeZoneId) ?? now;
            job.CompletedAt = null;
        }
        else if (created)
        {
            // Runs only as a workflow step or when triggered: a one-time job that has already run.
            job.ExecuteAt = now;
            job.CompletedAt = now;
        }

        scheduled.Add(job);

        return created;
    }

    private async Task<bool> ApplyWorkflowAsync(int projectId, GitWorkflowSpec spec, string user, DateTime now, CancellationToken cancellationToken)
    {
        await CheckIdIsFreeAsync(dbContext.Workflows, spec.Id, projectId, "workflow", cancellationToken);

        var definition = spec.Definition ?? new WorkflowDefinition();
        var jobIds = definition.Steps.Where(s => s.JobId.HasValue).Select(s => s.JobId.Value).Distinct().ToList();
        var existingJobs = await dbContext.ScheduledJobs.AsNoTracking().Where(j => jobIds.Contains(j.Id)).Select(j => j.Id).ToListAsync(cancellationToken);
        var errors = WorkflowVersioning.Validate(definition, existingJobs);

        if (errors.Count > 0)
            throw new FormatException(string.Join(" ", errors.Take(3)));

        var workflow = await dbContext.Workflows.AsTracking().FirstOrDefaultAsync(w => w.Id == spec.Id, cancellationToken);
        var created = workflow == null;

        if (created)
        {
            workflow = new Workflow { Id = spec.Id, ProjectId = projectId, CreationDate = now, CreatorUserName = user, Version = 1 };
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

            workflow.LastModificationDate = now;
            workflow.LastModifierUserName = user;
        }

        if (!string.IsNullOrWhiteSpace(spec.Cron) && ZonedCron.GetNextOccurrence(spec.Cron, now, spec.TimeZoneId ?? ScheduledJob.DefaultTimeZoneId) == null)
            throw new FormatException($"'{spec.Cron}' is not a cron expression with a next run.");

        workflow.Name = spec.Name.Trim();
        workflow.Description = spec.Description;
        workflow.Tags = string.Join(',', (spec.Tags ?? []).Distinct());
        workflow.IsActive = spec.IsActive;
        workflow.FailureStrategy = spec.FailureStrategy;
        workflow.MaxStepRetries = spec.MaxStepRetries;
        workflow.MaxRetryAfter = spec.MaxRetryAfter;
        workflow.TimeoutSeconds = spec.TimeoutSeconds;
        workflow.CronExpression = string.IsNullOrWhiteSpace(spec.Cron) ? null : spec.Cron;
        workflow.TimeZoneId = spec.TimeZoneId ?? ScheduledJob.DefaultTimeZoneId;
        workflow.OverlapPolicy = spec.OverlapPolicy;
        workflow.MaxConcurrentRuns = spec.MaxConcurrentRuns;
        workflow.ConcurrencyKey = string.IsNullOrWhiteSpace(spec.ConcurrencyKey) ? null : spec.ConcurrencyKey;
        workflow.ConcurrencyGroup = string.IsNullOrWhiteSpace(spec.ConcurrencyGroup) ? null : spec.ConcurrencyGroup.Trim();
        workflow.DeadlineSeconds = spec.DeadlineSeconds;
        workflow.ExposeAsTool = spec.ExposeAsTool;
        workflow.ScheduleInput = GitOpsFormat.DataText(spec.ScheduleInput);
        workflow.Definition = definition;
        workflow.DraftDefinition = null;

        // EF does not see changes inside the JSON column of a tracked entity unless told.
        if (!created)
            dbContext.Entry(workflow).Property(w => w.Definition).IsModified = true;

        return created;
    }

    private async Task<bool> ApplyCalendarAsync(int projectId, GitCalendarSpec spec, string user, DateTime now, CancellationToken cancellationToken)
    {
        await CheckIdIsFreeAsync(dbContext.ExclusionCalendars, spec.Id, projectId, "calendar", cancellationToken);

        if (spec.Weekdays.Any(d => d is < 0 or > 6))
            throw new FormatException("Weekdays are 0 (Sunday) to 6 (Saturday).");

        if (spec.DateRanges.Any(r => r == null || r.End < r.Start))
            throw new FormatException("A date range ends before it starts.");

        var calendar = await dbContext.ExclusionCalendars.AsTracking().FirstOrDefaultAsync(c => c.Id == spec.Id, cancellationToken);
        var created = calendar == null;

        if (created)
        {
            calendar = new ExclusionCalendar { Id = spec.Id, ProjectId = projectId, CreationDate = now, CreatorUserName = user };
            dbContext.ExclusionCalendars.Add(calendar);
        }
        else
        {
            calendar.LastModificationDate = now;
            calendar.LastModifierUserName = user;
        }

        calendar.Name = spec.Name.Trim();
        calendar.Description = spec.Description;
        calendar.Dates = [.. spec.Dates];
        calendar.DateRanges = [.. spec.DateRanges];
        calendar.Weekdays = [.. spec.Weekdays];

        return created;
    }

    private async Task<bool> ApplyRateLimitAsync(int projectId, GitRateLimitSpec spec, string user, DateTime now, CancellationToken cancellationToken)
    {
        await CheckIdIsFreeAsync(dbContext.RateLimits, spec.Id, projectId, "rate limit", cancellationToken);

        var name = spec.Name.Trim();

        if (name.Length > 100)
            throw new FormatException("A rate limit name is at most 100 characters.");

        if (spec.Limit < 1)
            throw new FormatException("limit is at least 1.");

        if (!Enum.IsDefined(spec.Window))
            throw new FormatException("window is second, minute, hour or day.");

        if (await dbContext.RateLimits.AnyAsync(l => l.ProjectId == projectId && l.Id != spec.Id && l.Name == name, cancellationToken))
            throw new InvalidOperationException($"Another rate limit is named '{name}'.");

        var limit = await dbContext.RateLimits.AsTracking().FirstOrDefaultAsync(l => l.Id == spec.Id, cancellationToken);
        var created = limit == null;

        if (created)
        {
            limit = new RateLimit { Id = spec.Id, ProjectId = projectId, CreationDate = now, CreatorUserName = user };
            dbContext.RateLimits.Add(limit);
        }
        else
        {
            limit.LastModificationDate = now;
            limit.LastModifierUserName = user;
        }

        limit.Name = name;
        limit.Limit = spec.Limit;
        limit.Window = spec.Window;
        limit.PerKey = spec.PerKey;
        limit.Description = spec.Description;

        return created;
    }

    private async Task<bool> ApplyAppAsync(int projectId, GitAppSpec spec, string user, DateTime now, CancellationToken cancellationToken)
    {
        await CheckIdIsFreeAsync(dbContext.Apps, spec.Id, projectId, "app", cancellationToken);

        var name = spec.Name.Trim();

        if (name.Length > 100)
            throw new FormatException("An app name is at most 100 characters.");

        if (await dbContext.Apps.AnyAsync(a => a.ProjectId == projectId && a.Id != spec.Id && a.Name == name, cancellationToken))
            throw new InvalidOperationException($"Another app is named '{name}'.");

        var workflowIds = spec.Definition?.WorkflowIds().ToList() ?? [];
        var found = await dbContext.Workflows.AsNoTracking().Where(w => w.ProjectId == projectId && workflowIds.Contains(w.Id)).Select(w => w.Id).ToListAsync(cancellationToken);
        var missing = workflowIds.Except(found).FirstOrDefault();

        if (missing != Guid.Empty)
            throw new InvalidOperationException($"The workflow {missing} is not in this project.");

        var jobIds = spec.Definition?.JobIds().ToList() ?? [];
        var foundJobs = await dbContext.ScheduledJobs.AsNoTracking().Where(j => j.ProjectId == projectId && jobIds.Contains(j.Id)).Select(j => j.Id).ToListAsync(cancellationToken);
        var missingJob = jobIds.Except(foundJobs).FirstOrDefault();

        if (missingJob != Guid.Empty)
            throw new InvalidOperationException($"The job {missingJob} is not in this project.");

        var app = await dbContext.Apps.AsTracking().FirstOrDefaultAsync(a => a.Id == spec.Id, cancellationToken);
        var created = app == null;

        if (created)
        {
            // The address is never in the repository: the app gets a new one, which its settings show.
            app = new FulowApp { Id = spec.Id, ProjectId = projectId, CreationDate = now, CreatorUserName = user };
            AppAddress.Set(app, WorkflowTriggerToken.Create(), cipher);
            dbContext.Apps.Add(app);
        }
        else
        {
            app.LastModificationDate = now;
            app.LastModifierUserName = user;
        }

        if (spec.IsPublished && !app.IsPublished)
            app.PublishedAt = now;

        app.Name = name;
        app.Description = spec.Description;
        app.Access = spec.Access;
        app.IsPublished = spec.IsPublished;
        app.Definition = (spec.Definition ?? new AppDefinition()).ToJson();
        app.Settings = new AppSettings { Roles = spec.Roles ?? [], AllowedOrigins = spec.AllowedOrigins ?? [] }.ToJson();

        return created;
    }

    private async Task<bool> ApplyConcurrencyGroupAsync(int projectId, GitConcurrencyGroupSpec spec, string user, DateTime now, CancellationToken cancellationToken)
    {
        await CheckIdIsFreeAsync(dbContext.ConcurrencyLimits, spec.Id, projectId, "concurrency group", cancellationToken);

        var name = spec.Name.Trim();

        if (name.Length > 100)
            throw new FormatException("A concurrency group name is at most 100 characters.");

        if (spec.MaxRuns is < 1 or > 10000)
            throw new FormatException("maxRuns is 1 to 10000.");

        if (await dbContext.ConcurrencyLimits.AnyAsync(g => g.ProjectId == projectId && g.Id != spec.Id && g.Name == name, cancellationToken))
            throw new InvalidOperationException($"Another concurrency group is named '{name}'.");

        var group = await dbContext.ConcurrencyLimits.AsTracking().FirstOrDefaultAsync(g => g.Id == spec.Id, cancellationToken);
        var created = group == null;

        if (created)
        {
            group = new ConcurrencyLimit { Id = spec.Id, ProjectId = projectId, CreationDate = now, CreatorUserName = user };
            dbContext.ConcurrencyLimits.Add(group);
        }
        else
        {
            group.LastModificationDate = now;
            group.LastModifierUserName = user;
        }

        group.Name = name;
        group.MaxRuns = spec.MaxRuns;
        group.Description = spec.Description;

        return created;
    }

    private async Task<bool> ApplyTriggerAsync(int projectId, GitTriggerSpec spec, string user, DateTime now, CancellationToken cancellationToken)
    {
        await CheckIdIsFreeAsync(dbContext.WorkflowTriggers, spec.Id, projectId, "trigger", cancellationToken);

        if (!await dbContext.Workflows.AnyAsync(w => w.Id == spec.WorkflowId && w.ProjectId == projectId, cancellationToken))
            throw new InvalidOperationException($"The workflow {spec.WorkflowId} it starts is not in the project.");

        // The same rules as the API: secrets are names of the project's secrets, written as secret://name in the file.
        var secretName = spec.Secret?[GitOpsFormat.SecretScheme.Length..];
        var config = spec.Config == null ? null : GitOpsFormat.ReferencesToSecrets(spec.Config);
        var settings = WorkflowTriggerSettings.Check(spec.TriggerKind, config, secretName, out var errors)
                       ?? throw new FormatException(string.Join(" ", errors.Take(3)));

        foreach (var name in settings.SecretNames)
        {
            if (!await dbContext.Secrets.AnyAsync(s => s.Name == name, cancellationToken))
                throw new InvalidOperationException($"The secret '{name}' is not in the project. Make it in Settings > Secrets, then pull again.");
        }

        if (settings.SourceId is Guid sourceId && !await dbContext.Workflows.AnyAsync(w => w.Id == sourceId, cancellationToken) && !await dbContext.ScheduledJobs.AnyAsync(j => j.Id == sourceId, cancellationToken))
            throw new InvalidOperationException($"The job or workflow {sourceId} it watches is not in the project.");

        if (settings.Endpoint != null)
        {
            var others = await dbContext.WorkflowTriggers.AsNoTracking().Where(t => t.Kind == WorkflowTriggerKind.Endpoint && t.Id != spec.Id).Select(t => new { t.Name, t.Config }).ToListAsync(cancellationToken);
            var clash = others.FirstOrDefault(t => WorkflowEndpoint.Read(t.Config)?.Shape == settings.Endpoint.Shape);

            if (clash != null)
                throw new InvalidOperationException($"The endpoint '{clash.Name}' already answers {settings.Endpoint.Method} /{settings.Endpoint.Path}.");
        }

        if (spec.Name.Trim().Length > 100)
            throw new FormatException("name: It may have at most 100 characters.");

        if (spec.RateLimitPerMinute is < 1 or > 10_000)
            throw new FormatException("rateLimitPerMinute: It must be from 1 to 10000.");

        if (spec.ResponseTimeoutSeconds is < 1 or > 300)
            throw new FormatException("responseTimeoutSeconds: It must be from 1 to 300.");

        var trigger = await dbContext.WorkflowTriggers.AsTracking().FirstOrDefaultAsync(t => t.Id == spec.Id, cancellationToken);
        var created = trigger == null;

        if (created)
        {
            trigger = new WorkflowTrigger { Id = spec.Id, ProjectId = projectId, Kind = spec.TriggerKind, CreationDate = now, CreatorUserName = user };

            // Webhooks, forms and chats are reached with a token, which is never kept in the repository: a new one is
            // made, and shown by rotating it in the panel.
            if (spec.TriggerKind is WorkflowTriggerKind.Webhook or WorkflowTriggerKind.Form or WorkflowTriggerKind.Chat)
                trigger.TokenHash = WorkflowTriggerToken.Hash(WorkflowTriggerToken.Create());

            dbContext.WorkflowTriggers.Add(trigger);
        }
        else
        {
            if (trigger.Kind != spec.TriggerKind)
                throw new InvalidOperationException($"The trigger is a {trigger.Kind} trigger; its kind cannot change. Give the file a new id to make a new trigger.");

            trigger.LastModificationDate = now;
            trigger.LastModifierUserName = user;
        }

        if (trigger.Config != settings.Config)
        {
            trigger.Config = settings.Config;
            trigger.NextCheckAt = null;
        }

        trigger.WorkflowId = spec.WorkflowId;
        trigger.Name = spec.Name.Trim();
        trigger.IsEnabled = spec.IsEnabled;
        trigger.RateLimitPerMinute = spec.RateLimitPerMinute;
        trigger.ResponseTimeoutSeconds = spec.ResponseTimeoutSeconds;
        trigger.SecretName = spec.TriggerKind is WorkflowTriggerKind.Webhook or WorkflowTriggerKind.Endpoint ? secretName?.Trim().ToLowerInvariant() : null;
        trigger.SourceId = settings.SourceId;

        return created;
    }

    private async Task DeleteAsync(int projectId, GitSyncPlanItem item, List<Guid> removed, CancellationToken cancellationToken)
    {
        var id = item.Id;

        switch (item.Kind)
        {
            case GitItemKind.App:
                await dbContext.Apps.Where(a => a.Id == id && a.ProjectId == projectId).ExecuteDeleteAsync(cancellationToken);
                break;

            case GitItemKind.Trigger:
                var trigger = await dbContext.WorkflowTriggers.AsTracking().FirstOrDefaultAsync(t => t.Id == id, cancellationToken);

                if (trigger != null)
                {
                    dbContext.WorkflowTriggers.Remove(trigger);

                    if (triggerResources != null)
                        _ = await triggerResources.ReleaseAsync(trigger, cancellationToken);
                }

                break;

            case GitItemKind.Job:
                if (await dbContext.JobOccurrences.AnyAsync(o => o.JobId == id && (o.Status == JobOccurrenceStatus.Running || o.Status == JobOccurrenceStatus.Queued), cancellationToken))
                    throw new InvalidOperationException("It has a running or queued occurrence; delete it when that ends.");

                var job = await dbContext.ScheduledJobs.AsTracking().FirstOrDefaultAsync(j => j.Id == id, cancellationToken);

                if (job != null)
                {
                    dbContext.ScheduledJobs.Remove(job);
                    removed.Add(id);
                }

                break;

            case GitItemKind.Workflow:
                var workflow = await dbContext.Workflows.AsTracking().FirstOrDefaultAsync(w => w.Id == id, cancellationToken);

                if (workflow != null)
                {
                    dbContext.Workflows.Remove(workflow);

                    // The jobs of its inline steps go with it, as when it is deleted in the panel.
                    await dbContext.ScheduledJobs.Where(j => j.OwnerWorkflowId == id).ExecuteDeleteAsync(cancellationToken);
                }

                break;

            case GitItemKind.RateLimit:
                var limit = await dbContext.RateLimits.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, cancellationToken);

                if (limit != null)
                {
                    // The uses are in a JSON column; the jobs of a project that use any limit are few.
                    var uses = await dbContext.ScheduledJobs.AsNoTracking().Where(j => j.ProjectId == projectId).Select(j => j.RateLimits).ToListAsync(cancellationToken);

                    if (uses.Any(list => (list ?? []).Any(u => string.Equals(u.Name, limit.Name, StringComparison.Ordinal))))
                        throw new InvalidOperationException("Jobs still spend from it. Remove it from those jobs first.");

                    await dbContext.RateLimits.Where(l => l.Id == id).ExecuteDeleteAsync(cancellationToken);
                }

                break;

            case GitItemKind.ConcurrencyLimit:
                var group = await dbContext.ConcurrencyLimits.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id, cancellationToken);

                if (group != null)
                {
                    if (await dbContext.ScheduledJobs.AnyAsync(j => j.ProjectId == projectId && j.ConcurrencyGroup == group.Name, cancellationToken)
                        || await dbContext.Workflows.AnyAsync(w => w.ProjectId == projectId && w.ConcurrencyGroup == group.Name, cancellationToken))
                        throw new InvalidOperationException("Jobs or workflows still use it. Remove it from them first.");

                    await dbContext.ConcurrencyLimits.Where(g => g.Id == id).ExecuteDeleteAsync(cancellationToken);
                }

                break;

            default:
                if (await dbContext.ScheduledJobs.AnyAsync(j => j.ExclusionCalendarIds.Contains(id), cancellationToken))
                    throw new InvalidOperationException("Jobs still use it. Remove it from those jobs first.");

                await dbContext.ExclusionCalendars.Where(c => c.Id == id).ExecuteDeleteAsync(cancellationToken);
                break;
        }
    }

    // Ids are kept across instances. The same repository pulled into two projects of one instance would move items
    // between them; the second project is refused instead.
    private static async Task CheckIdIsFreeAsync<T>(DbSet<T> set, Guid id, int projectId, string kind, CancellationToken cancellationToken) where T : class, IProjectScoped
    {
        var owner = await set.IgnoreQueryFilters([FulowDbContext.ProjectFilterName]).AsNoTracking()
                             .Where(e => EF.Property<Guid>(e, "Id") == id)
                             .Select(e => (int?)e.ProjectId)
                             .FirstOrDefaultAsync(cancellationToken);

        if (owner != null && owner != projectId)
            throw new InvalidOperationException($"The {kind} id {id} belongs to another project of this Fulow. Give the item a new id in its file.");
    }

    private async Task ScheduleAsync(List<ScheduledJob> jobs, List<Guid> removed, CancellationToken cancellationToken)
    {
        foreach (var id in removed)
        {
            try
            {
                await schedulerStore.RemoveFromScheduledSetAsync(id, cancellationToken);
                await schedulerStore.RemoveCachedJobAsync(id, cancellationToken);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Deleted job {JobId} could not be taken off the schedule.", id);
            }
        }

        foreach (var job in jobs.DistinctBy(j => j.Id))
        {
            try
            {
                await schedulerStore.RemoveCachedJobAsync(job.Id, cancellationToken);

                if (job.IsActive && job.CompletedAt == null && job.CronExpression != null)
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
                logger.LogWarning(ex, "Pulled job {JobId} could not be put on the schedule; it is scheduled at the next startup recovery.", job.Id);
            }
        }
    }

    #endregion

    #region Helpers

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    private async Task<GitOpsSnapshot> LoadProjectAsync(int projectId, CancellationToken cancellationToken)
    {
        var jobs = await dbContext.ScheduledJobs.AsNoTracking().Where(j => j.ProjectId == projectId && !j.IsExternal).ToListAsync(cancellationToken);
        var workflows = await dbContext.Workflows.AsNoTracking().Where(w => w.ProjectId == projectId).ToListAsync(cancellationToken);
        var calendars = await dbContext.ExclusionCalendars.AsNoTracking().Where(c => c.ProjectId == projectId).ToListAsync(cancellationToken);
        var triggers = await dbContext.WorkflowTriggers.AsNoTracking().Where(t => t.ProjectId == projectId).ToListAsync(cancellationToken);
        var rateLimits = await dbContext.RateLimits.AsNoTracking().Where(l => l.ProjectId == projectId).ToListAsync(cancellationToken);
        var groups = await dbContext.ConcurrencyLimits.AsNoTracking().Where(g => g.ProjectId == projectId).ToListAsync(cancellationToken);
        var apps = await dbContext.Apps.AsNoTracking().Where(a => a.ProjectId == projectId).ToListAsync(cancellationToken);

        return GitOpsFormat.FromProject(jobs, workflows, calendars, triggers, rateLimits, groups, apps);
    }

    private async Task<GitSyncConnection> RequireConnectionAsync(int projectId, CancellationToken cancellationToken)
        => await dbContext.GitSyncConnections.AsNoTracking().FirstOrDefaultAsync(c => c.ProjectId == projectId, cancellationToken)
           ?? throw new GitOperationException("The project is not connected to a Git repository.");

    private async Task<GitRemote> RemoteAsync(GitSyncConnection connection, CancellationToken cancellationToken)
    {
        string credential = null;

        if (connection.AuthKind != GitAuthKind.None)
        {
            credential = await secretProvider.GetSecretAsync(connection.SecretName ?? string.Empty, connection.ProjectId, cancellationToken);

            if (string.IsNullOrEmpty(credential))
                throw new GitOperationException($"The project secret '{connection.SecretName}' with the Git credential does not exist any more.");
        }

        return new GitRemote(connection.RepositoryUrl, connection.Branch, connection.AuthKind, credential, connection.TokenUserName);
    }

    private async Task RecordAsync(GitSyncConnection connection, string operation, string status, string message, GitSyncConnection tracked, CancellationToken cancellationToken)
    {
        var now = Now;
        var text = message?.Length > 2000 ? message[..2000] : message;

        if (tracked != null)
        {
            tracked.LastOperation = operation;
            tracked.LastStatus = status;
            tracked.LastMessage = text;
            tracked.LastOperationAt = now;

            // The state is a JSON column; EF does not see a replaced dictionary of a tracked entity unless told.
            dbContext.Entry(tracked).Property(c => c.SyncState).IsModified = true;

            await dbContext.SaveChangesAsync(cancellationToken);

            return;
        }

        await dbContext.GitSyncConnections.Where(c => c.Id == connection.Id)
                       .ExecuteUpdateAsync(s => s.SetProperty(c => c.LastOperation, operation)
                                                 .SetProperty(c => c.LastStatus, status)
                                                 .SetProperty(c => c.LastMessage, text)
                                                 .SetProperty(c => c.LastOperationAt, now), cancellationToken);
    }

    private static string Describe(GitSyncPlan plan)
    {
        var s = plan.Summary;

        return $"{Short(plan.Commit) ?? "empty branch"}: {s.Creates} to create, {s.Updates} to update, {s.Deletes} to delete, {s.Conflicts} conflict(s), {s.PendingPush} waiting for a push{(plan.Errors.Count > 0 ? $", {plan.Errors.Count} unreadable file(s)" : string.Empty)}.";
    }

    private static string Short(string commit) => commit?.Length > 10 ? commit[..10] : commit;

    /// <summary>
    /// The repository URL as stored. https and ssh only; credentials do not belong in the URL.
    /// </summary>
    /// <exception cref="ArgumentException">It is not one.</exception>
    public static string NormalizeUrl(string url)
    {
        var text = url?.Trim() ?? string.Empty;

        if (text.Length is 0 or > 500)
            throw new ArgumentException("RepositoryUrl: Enter the URL of the repository.");

        if (text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
                throw new ArgumentException("RepositoryUrl: The URL is not valid.");

            if (uri.Scheme == Uri.UriSchemeHttps && !string.IsNullOrEmpty(uri.UserInfo))
                throw new ArgumentException("RepositoryUrl: Put the token in a project secret, not in the URL.");

            return text;
        }

        // scp-like: git@github.com:owner/repo.git
        if (ScpLikeUrl().IsMatch(text))
            return text;

        throw new ArgumentException("RepositoryUrl: Use an https URL (https://host/owner/repo.git) or an ssh one (git@host:owner/repo.git).");
    }

    /// <summary>
    /// The branch as stored.
    /// </summary>
    /// <exception cref="ArgumentException">It is not a valid branch name.</exception>
    public static string NormalizeBranch(string branch)
    {
        var text = string.IsNullOrWhiteSpace(branch) ? "main" : branch.Trim();

        if (!BranchName().IsMatch(text) || text.Contains("..", StringComparison.Ordinal) || text.EndsWith('/') || text.EndsWith(".lock", StringComparison.Ordinal) || text.StartsWith('-'))
            throw new ArgumentException("Branch: Use a branch name such as main or fulow/prod.");

        return text;
    }

    [GeneratedRegex(@"^[A-Za-z0-9._-]+@[A-Za-z0-9.-]+:[A-Za-z0-9._~/-]+$")]
    private static partial Regex ScpLikeUrl();

    [GeneratedRegex(@"^[A-Za-z0-9._/-]{1,200}$")]
    private static partial Regex BranchName();

    #endregion
}
