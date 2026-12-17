using Fulow.Ai;
using Fulow.Application.Dtos.NotificationDtos;
using Fulow.Application.Features.Ai.Agent;
using Fulow.Application.Features.Ai.Assistant;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Ai;
using Fulow.Domain;
using Fulow.Domain.Enums;
using Fulow.Infrastructure.Persistence.Context;
using Fulow.Application.Features.Ai;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Milvasoft.Core.Abstractions;
using Milvasoft.Fulow.Sdk.Utils;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fulow.Infrastructure.BackgroundServices;

/// <summary>
/// The background agent. Events the platform reports become investigations of projects whose agent is on and whose rule for
/// the event is on; the same problem within a rule's cooldown adds to the open investigation. An investigation runs the
/// read-only tools as the agent's own identity and ends with a report; a change it suggests waits as a proposal for a user.
/// Investigations are claimed in the database, so several API servers share the work and none runs one twice.
/// </summary>
public class BackgroundAgentService(IServiceProvider serviceProvider, BackgroundAgentEvents events, TimeProvider timeProvider, ILoggerFactory loggerFactory) : BackgroundService
{
    private static readonly TimeSpan _interval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _claim = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan _keep = TimeSpan.FromDays(90);
    private DateTime _lastCleanup;
    private readonly string _instanceId = $"agent-{Environment.MachineName}-{Guid.CreateVersion7():N}";
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<BackgroundAgentService>();

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var intake = Task.Run(() => IntakeAsync(stoppingToken), stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = 0;

            try
            {
                await QueueDigestsAsync(stoppingToken);
                await CleanUpAsync(stoppingToken);
                worked = await RunPassAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.Warning(ex, "The background agent's pass failed");
            }

            if (worked == 0)
            {
                try { await Task.Delay(_interval, timeProvider, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }
        }

        try { await intake; }
        catch (OperationCanceledException) { }
    }

    #region Intake

    private async Task IntakeAsync(CancellationToken cancellationToken)
    {
        await foreach (var item in events.Reader.ReadAllAsync(cancellationToken))
        {
            try
            {
                await TakeAsync(item, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Warning(ex, "The background agent could not take an event {Event}", item.Event);
            }
        }
    }

    /// <summary>Turns an event into an investigation, or adds it to the open one about the same problem.</summary>
    public async Task TakeAsync(BackgroundAgentEvent item, CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

        if (item.RunIds != null)
        {
            var failed = await db.WorkflowRuns.IgnoreQueryFilters([FulowDbContext.ProjectFilterName]).AsNoTracking()
                                 .Where(r => item.RunIds.Contains(r.Id) && r.Status == WorkflowStatus.Failed && !(r.ParentRunId != null && r.TestDefinition != null))
                                 .Select(r => new { r.Id, r.ProjectId, r.WorkflowId, Name = r.Workflow.Name, r.Error })
                                 .ToListAsync(cancellationToken);

            foreach (var run in failed)
                await TakeAsync(db, new BackgroundAgentEvent(run.ProjectId, AgentEventType.WorkflowRunFailed, $"workflow:{run.WorkflowId}", $"Workflow '{run.Name}' run failed",
                                                             $"Workflow id {run.WorkflowId}, run id {run.Id}.\nError: {run.Error}"), cancellationToken);

            return;
        }

        await TakeAsync(db, item, cancellationToken);
    }

    private async Task TakeAsync(FulowDbContext db, BackgroundAgentEvent item, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;

        var on = await db.AgentSettings.IgnoreQueryFilters([FulowDbContext.ProjectFilterName]).AnyAsync(s => s.ProjectId == item.ProjectId && s.IsEnabled, cancellationToken);
        var watch = await db.AgentWatches.IgnoreQueryFilters([FulowDbContext.ProjectFilterName]).AsNoTracking().FirstOrDefaultAsync(w => w.ProjectId == item.ProjectId && w.Event == item.Event && w.IsEnabled, cancellationToken);

        if (!on || watch == null || !BackgroundAgentRules.Matches(watch, item.Subject) || BackgroundAgentRules.IsQuiet(watch, now))
            return;

        var since = now.AddMinutes(-Math.Max(1, watch.CooldownMinutes));

        // 500 failures of one job are one investigation that counts them.
        var added = await db.AgentTasks.IgnoreQueryFilters([FulowDbContext.ProjectFilterName])
                            .Where(t => t.ProjectId == item.ProjectId && t.Fingerprint == item.Fingerprint && t.CreatedAt >= since)
                            .ExecuteUpdateAsync(s => s.SetProperty(t => t.Count, t => t.Count + 1).SetProperty(t => t.UpdatedAt, now), cancellationToken);

        if (added > 0)
            return;

        db.AgentTasks.Add(new AgentTask
        {
            Id = Guid.CreateVersion7(),
            ProjectId = item.ProjectId,
            Event = item.Event,
            Fingerprint = item.Fingerprint,
            Subject = item.Subject,
            Details = item.Details,
            Status = AgentTaskStatus.Queued,
            WakeAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        });

        await db.SaveChangesAsync(cancellationToken);
    }

    #endregion

    #region Daily summary

    private async Task QueueDigestsAsync(CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FulowDbContext>();
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var today = now.Date;

        var due = (await db.AgentSettings.IgnoreQueryFilters([FulowDbContext.ProjectFilterName]).AsNoTracking()
                           .Where(s => s.IsEnabled && s.DigestHour != null && s.DigestHour <= now.Hour && (s.LastDigestAt == null || s.LastDigestAt < today))
                           .ToListAsync(cancellationToken))
                  .Where(s => BackgroundAgentRules.DigestDue(s, now))
                  .ToList();

        foreach (var setting in due)
        {
            // The update decides which server queues it.
            var claimed = await db.AgentSettings.IgnoreQueryFilters([FulowDbContext.ProjectFilterName])
                                  .Where(s => s.Id == setting.Id && (s.LastDigestAt == null || s.LastDigestAt < today))
                                  .ExecuteUpdateAsync(s => s.SetProperty(x => x.LastDigestAt, now), cancellationToken);

            if (claimed == 0)
                continue;

            db.AgentTasks.Add(new AgentTask
            {
                Id = Guid.CreateVersion7(),
                ProjectId = setting.ProjectId,
                Event = AgentEventType.Digest,
                Fingerprint = $"digest:{today:yyyy-MM-dd}",
                Subject = $"Daily summary, {today:yyyy-MM-dd}",
                Status = AgentTaskStatus.Queued,
                WakeAt = now,
                CreatedAt = now,
                UpdatedAt = now,
            });

            await db.SaveChangesAsync(cancellationToken);
        }
    }

    // Investigations are kept for 90 days; their proposals go with them (cascade).
    private async Task CleanUpAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;

        if (now - _lastCleanup < TimeSpan.FromHours(1))
            return;

        _lastCleanup = now;

        await using var scope = serviceProvider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<FulowDbContext>();
        var before = now - _keep;

        await db.AgentTasks.IgnoreQueryFilters([FulowDbContext.ProjectFilterName]).Where(t => t.CreatedAt < before && t.Status != AgentTaskStatus.Running).ExecuteDeleteAsync(cancellationToken);
    }

    #endregion

    #region Investigations

    /// <summary>Claims due investigations and runs them; answers how many it ran.</summary>
    public async Task<int> RunPassAsync(CancellationToken cancellationToken)
    {
        List<Guid> claimed;
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var expires = now.Add(_claim);

        await using (var scope = serviceProvider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<FulowDbContext>();

            claimed = await db.Database.SqlQuery<Guid>($"""
                UPDATE "AgentTasks" t SET "ClaimedBy" = {_instanceId}, "ClaimExpiresAt" = {expires}, "Status" = {(byte)AgentTaskStatus.Running}
                FROM (SELECT "Id" FROM "AgentTasks"
                      WHERE ("Status" = {(byte)AgentTaskStatus.Queued} AND "WakeAt" <= {now})
                         OR ("Status" = {(byte)AgentTaskStatus.Running} AND "ClaimExpiresAt" < {now})
                      ORDER BY "WakeAt" LIMIT {BackgroundAgentRules.AtOnce} FOR UPDATE SKIP LOCKED) due
                WHERE t."Id" = due."Id" RETURNING t."Id" AS "Value"
                """).ToListAsync(cancellationToken);
        }

        await Task.WhenAll(claimed.Select(id => RunAsync(id, cancellationToken)));

        return claimed.Count;
    }

    private async Task RunAsync(Guid taskId, CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<FulowDbContext>();
        var task = await db.AgentTasks.IgnoreQueryFilters([FulowDbContext.ProjectFilterName]).AsTracking().FirstAsync(t => t.Id == taskId, cancellationToken);

        try
        {
            var (status, summary, steps) = await InvestigateAsync(services, db, task, cancellationToken);

            await FinishAsync(db, task, status, summary, steps, cancellationToken);

            if (status == AgentTaskStatus.Done)
                await NotifyAsync(services, task, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            var attempt = task.Attempt + 1;
            var now = timeProvider.GetUtcNow().UtcDateTime;
            var last = attempt >= BackgroundAgentRules.MaxAttempts;

            _logger.Warning(ex, "Investigation {TaskId} of the background agent failed (attempt {Attempt})", task.Id, attempt);

            await db.AgentTasks.IgnoreQueryFilters([FulowDbContext.ProjectFilterName])
                    .Where(t => t.Id == task.Id && t.ClaimedBy == _instanceId)
                    .ExecuteUpdateAsync(s => s.SetProperty(t => t.Attempt, attempt)
                                              .SetProperty(t => t.Status, last ? AgentTaskStatus.Failed : AgentTaskStatus.Queued)
                                              .SetProperty(t => t.Summary, last ? $"The investigation failed: {ex.Message}" : null)
                                              .SetProperty(t => t.WakeAt, now.AddSeconds(Math.Min(600, 30 * Math.Pow(2, attempt))))
                                              .SetProperty(t => t.ClaimedBy, (string)null)
                                              .SetProperty(t => t.ClaimExpiresAt, (DateTime?)null)
                                              .SetProperty(t => t.FinishedAt, last ? now : null)
                                              .SetProperty(t => t.UpdatedAt, now), CancellationToken.None);
        }
    }

    private async Task<(AgentTaskStatus Status, string Summary, string Steps)> InvestigateAsync(IServiceProvider services, FulowDbContext db, AgentTask task, CancellationToken cancellationToken)
    {
        var setting = await db.AgentSettings.IgnoreQueryFilters([FulowDbContext.ProjectFilterName]).AsTracking().FirstOrDefaultAsync(s => s.ProjectId == task.ProjectId, cancellationToken);

        if (setting is not { IsEnabled: true })
            return (AgentTaskStatus.Skipped, "The background agent was turned off.", null);

        var connection = setting.ConnectionId is { } connectionId
            ? await db.AiConnections.IgnoreQueryFilters([FulowDbContext.ProjectFilterName]).AsNoTracking().FirstOrDefaultAsync(c => c.Id == connectionId && c.ProjectId == task.ProjectId && c.IsEnabled, cancellationToken)
            : null;

        if (connection == null)
            return (AgentTaskStatus.Skipped, "The background agent has no AI connection. Choose one under Settings > AI > Background agent.", null);

        var now = timeProvider.GetUtcNow().UtcDateTime;

        if (setting.DailyLimit is { } limit)
        {
            var spent = await db.AiUsages.IgnoreQueryFilters([FulowDbContext.ProjectFilterName])
                                .Where(u => u.ProjectId == task.ProjectId && u.Operation == "agent" && u.CreatedAt >= now.Date)
                                .SumAsync(u => u.Cost ?? u.EstimatedCost ?? 0, cancellationToken);

            if (spent >= limit)
            {
                // Said once a day, in the inbox; the investigations of the day are skipped.
                if (setting.LastLimitNoticeAt == null || setting.LastLimitNoticeAt < now.Date)
                {
                    setting.LastLimitNoticeAt = now;
                    await db.SaveChangesAsync(cancellationToken);
                    await NotifyAsync(services, task, cancellationToken, $"The background agent reached its daily limit ({limit}) and stops until tomorrow (UTC).");
                }

                return (AgentTaskStatus.Skipped, $"Skipped: the background agent reached its daily limit ({limit}).", null);
            }
        }

        var projectName = await db.Projects.AsNoTracking().Where(p => p.Id == task.ProjectId).Select(p => p.Name).FirstOrDefaultAsync(cancellationToken) ?? "project";
        var projectContext = services.GetRequiredService<IProjectContext>();
        var tools = services.GetRequiredService<IAssistantTools>();
        var client = services.GetRequiredService<IAiConnectionClient>();
        var masking = services.GetRequiredService<ProjectSecretMasking>();

        using var project = projectContext.EnterProjectScope(task.ProjectId);
        using var agent = AgentIdentity.Enter();

        var all = await tools.ListAsync(cancellationToken);
        var readOnly = all.Where(t => t.IsReadOnly && !BackgroundAgentRules.Excluded.Contains(t.Name)).ToList();
        var digest = task.Event == AgentEventType.Digest;
        var changing = digest ? new HashSet<string>(StringComparer.Ordinal) : all.Where(t => !t.IsReadOnly).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        var available = digest ? readOnly : [.. readOnly, BackgroundAgentRules.ProposeToolDefinition(changing)];
        var definitions = available.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => new AiToolDefinition(t.Name, t.Description, t.InputSchema)).ToList();

        var messages = new List<AiMessage>
        {
            new()
            {
                Role = AiMessageRole.User,
                Text = digest
                    ? $"Write the daily summary for {now:yyyy-MM-dd HH:mm} UTC."
                    : $"<event type=\"{task.Event}\" times=\"{task.Count}\" first=\"{task.CreatedAt:u}\">\n{task.Subject}\n{masking.Mask(task.Details)}\n</event>",
            }
        };

        var steps = new JsonArray();
        var proposals = 0;

        for (var turn = 0; turn < BackgroundAgentRules.MaxTurns; turn++)
        {
            var completion = await client.CompleteAsync(connection, new AiCompletionRequest
            {
                SystemPrompt = digest ? BackgroundAgentRules.DigestInstructions(projectName) : BackgroundAgentRules.Instructions(projectName),
                Messages = [.. messages],
                Tools = turn == BackgroundAgentRules.MaxTurns - 1 ? [] : definitions,
                MaxTokens = 4_000,
                StableSystemPrompt = true,
                CacheKey = $"agent:{task.Id:N}",
            }, new AiCallContext { Operation = "agent", UserName = AgentIdentity.Name, TimeoutSeconds = 300 }, cancellationToken);

            messages.Add(new AiMessage { Role = AiMessageRole.Assistant, Text = completion.Text, ToolCalls = completion.ToolCalls, ProviderContent = completion.ProviderContent });

            if (completion.ToolCalls.Count == 0)
                return (AgentTaskStatus.Done, masking.Mask(string.IsNullOrWhiteSpace(completion.Text) ? "(no report)" : completion.Text.Trim()), steps.ToJsonString());

            var results = new List<AiToolResult>();

            foreach (var call in completion.ToolCalls)
            {
                AssistantToolResult result;

                if (call.Name == BackgroundAgentRules.ProposeTool && !digest)
                {
                    var (tool, arguments, reason, error) = BackgroundAgentRules.ReadProposal(call.Arguments, changing);

                    if (error != null)
                        result = new AssistantToolResult(error, true);
                    else if (proposals >= BackgroundAgentRules.MaxProposals)
                        result = new AssistantToolResult($"At most {BackgroundAgentRules.MaxProposals} proposals per investigation.", true);
                    else
                    {
                        proposals++;
                        db.AgentProposals.Add(new AgentProposal
                        {
                            Id = Guid.CreateVersion7(),
                            ProjectId = task.ProjectId,
                            TaskId = task.Id,
                            ToolName = tool,
                            Arguments = masking.Mask(arguments),
                            Reason = masking.Mask(reason),
                            Status = AgentProposalStatus.Pending,
                            CreatedAt = now,
                            ExpiresAt = now.AddDays(AgentProposal.ValidDays),
                        });
                        await db.SaveChangesAsync(cancellationToken);
                        result = new AssistantToolResult("Proposed. A person will decide.", false);
                    }
                }
                else if (readOnly.Any(t => t.Name == call.Name))
                {
                    result = await tools.InvokeAsync(call.Name, call.Arguments, cancellationToken);
                    await masking.LearnAsync(task.ProjectId, result.Content, cancellationToken);
                    result = result with { Content = AssistantCompaction.Cut(masking.Mask(result.Content) ?? string.Empty, 12_000) };
                }
                else
                    result = new AssistantToolResult("That tool is not available to the background agent; it can only read, and propose changes.", true);

                results.Add(new AiToolResult(call.Id, call.Name, result.Content, result.IsError));
                steps.Add(new JsonObject { ["tool"] = call.Name, ["arguments"] = AssistantCompaction.Cut(call.Arguments, 500), ["error"] = result.IsError, ["result"] = AssistantCompaction.Cut(result.Content, 300) });
            }

            messages.Add(new AiMessage { Role = AiMessageRole.Tool, ToolResults = results });
        }

        return (AgentTaskStatus.Done, "The investigation used up its turns without a report.", steps.ToJsonString());
    }

    private async Task FinishAsync(FulowDbContext db, AgentTask task, AgentTaskStatus status, string summary, string steps, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;

        await db.AgentTasks.IgnoreQueryFilters([FulowDbContext.ProjectFilterName])
                .Where(t => t.Id == task.Id && t.ClaimedBy == _instanceId)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.Status, status)
                                          .SetProperty(t => t.Summary, summary)
                                          .SetProperty(t => t.Steps, steps)
                                          .SetProperty(t => t.ClaimedBy, (string)null)
                                          .SetProperty(t => t.ClaimExpiresAt, (DateTime?)null)
                                          .SetProperty(t => t.FinishedAt, now)
                                          .SetProperty(t => t.UpdatedAt, now), CancellationToken.None);

        task.Summary = summary;
    }

    // The inbox of the people who get agent reports (Settings > Notifications decides who).
    private async Task NotifyAsync(IServiceProvider services, AgentTask task, CancellationToken cancellationToken, string text = null)
    {
        try
        {
            await services.GetRequiredService<INotificationService>().PublishAsync(new InternalNotificationRequest
            {
                Type = AlertType.AgentReport,
                Text = text ?? $"{task.Subject}: {AssistantCompaction.Cut(task.Summary, 300)}",
                ActionLink = "/settings/ai-agent",
                Data = new { taskId = task.Id, projectId = task.ProjectId },
            }, null, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Warning(ex, "The report of investigation {TaskId} could not be put in the inbox", task.Id);
        }
    }

    #endregion
}
