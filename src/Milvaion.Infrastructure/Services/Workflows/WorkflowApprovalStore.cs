using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Approvals;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Application.Workflows;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Workflows;

/// <summary>
/// The approvals of Approval nodes: their step runs, and the tokens that were used to answer them.
/// </summary>
public sealed class WorkflowApprovalStore(MilvaionDbContext dbContext, IProjectContext projectContext, IWorkflowEngineSignal engineSignal = null) : IApprovalRecordStore, IWorkflowApprovalResponder
{
    /// <inheritdoc/>
    public async Task<ApprovalRecord> FindAsync(Guid approvalId, Guid tokenId, CancellationToken cancellationToken = default)
    {
        // Links name the approval; its project comes with it.
        using var scope = projectContext.EnterSystemScope();

        var approval = await dbContext.WorkflowStepRuns.AsNoTracking().Include(s => s.Run).FirstOrDefaultAsync(s => s.Id == approvalId && s.NodeType == WorkflowNodeType.Approval, cancellationToken);
        var asked = WorkflowApprovals.Read(approval?.Input);

        if (approval == null || asked == null)
            return null;

        return new ApprovalRecord
        {
            Title = asked.Title,
            Message = asked.Message,
            // An approval of a run that ended waits for nothing.
            IsPending = approval.Status == WorkflowStepStatus.Running && (approval.WakeAt == null || approval.WakeAt > DateTime.UtcNow)
                        && approval.Run?.Status is WorkflowStatus.Pending or WorkflowStatus.Running,
            ExpiresAt = approval.WakeAt,
            TokenUsed = await dbContext.WorkflowApprovalTokens.AnyAsync(t => t.TokenId == tokenId, cancellationToken),
            RequiresForm = asked.Form != null,
            ProjectId = approval.ProjectId,
            ApproverRoles = asked.ApproverRoles,
            AllowLinkDecision = asked.AllowLinkDecision,
        };
    }

    /// <inheritdoc/>
    public Task<bool> TryRespondAsync(ApprovalDecision decision, CancellationToken cancellationToken = default) => TryRespondAsync(decision, null, cancellationToken);

    /// <inheritdoc/>
    public async Task<bool> TryRespondAsync(ApprovalDecision decision, JsonNode form, CancellationToken cancellationToken = default)
    {
        using var scope = projectContext.EnterSystemScope();

        var runId = Guid.Empty;

        var answered = await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(ct);

            var now = DateTime.UtcNow;

            // A token is used once, also when two answers come at the same time.
            var used = await dbContext.Database.ExecuteSqlAsync($"""INSERT INTO "WorkflowApprovalTokens" ("TokenId", "ApprovalId", "UsedAt") VALUES ({decision.TokenId}, {decision.ApprovalId}, {now}) ON CONFLICT DO NOTHING""", ct);

            if (used == 0)
                return false;

            var output = WorkflowApprovals.CreateOutput(decision.Approved,
                                                        decision.Comment,
                                                        form,
                                                        decision.RespondedBy == ApprovalResponderKind.Link ? "link" : "user",
                                                        decision.UserName,
                                                        decision.Channel,
                                                        decision.Address,
                                                        now);

            var port = decision.Approved ? WorkflowRunPlanner.ApprovedPort : WorkflowRunPlanner.RejectedPort;

            // Only while it waits, has not timed out and its run is still active.
            var changed = await dbContext.WorkflowStepRuns.Where(s => s.Id == decision.ApprovalId && s.NodeType == WorkflowNodeType.Approval && s.Status == WorkflowStepStatus.Running && (s.WakeAt == null || s.WakeAt > now)
                                                                      && (s.Run.Status == WorkflowStatus.Pending || s.Run.Status == WorkflowStatus.Running))
                                                          .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, WorkflowStepStatus.Completed)
                                                                                    .SetProperty(r => r.Port, port)
                                                                                    .SetProperty(r => r.Output, output)
                                                                                    .SetProperty(r => r.EndedAt, (DateTime?)now)
                                                                                    .SetProperty(r => r.WakeAt, (DateTime?)null)
                                                                                    .SetProperty(r => r.UpdatedAt, now), ct);

            if (changed == 0)
            {
                await transaction.RollbackAsync(ct);
                return false;
            }

            runId = await dbContext.WorkflowStepRuns.Where(s => s.Id == decision.ApprovalId).Select(s => s.RunId).FirstAsync(ct);

            await transaction.CommitAsync(ct);

            return true;
        }, cancellationToken);

        if (answered && engineSignal != null)
            await engineSignal.RunChangedAsync(runId, CancellationToken.None);

        return answered;
    }
}

/// <summary>
/// Sends approvals that start to wait to their notification channels, with a link each.
/// </summary>
public sealed class WorkflowApprovalNotifier(INotificationChannelRegistry channels,
                                             IApprovalLinkService links,
                                             IOptions<Application.Utils.Models.Options.AlertingOptions> alerting,
                                             ILoggerFactory loggerFactory,
                                             MilvaionDbContext dbContext)
{
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<WorkflowApprovalNotifier>();

    /// <summary>
    /// How long a link of an approval without a timeout works.
    /// </summary>
    public static readonly TimeSpan LinkLifetime = TimeSpan.FromDays(30);

    /// <summary>
    /// Sends the approvals and records the channels that took them. A channel that fails is logged; the approval still
    /// waits and can be answered in Milvaion.
    /// </summary>
    public async Task NotifyAsync(IEnumerable<WorkflowStepRun> approvals, CancellationToken cancellationToken)
    {
        foreach (var approval in approvals)
        {
            var asked = WorkflowApprovals.Read(approval.Input);

            if (asked == null)
                continue;

            var expiresAt = approval.WakeAt ?? DateTime.UtcNow.Add(LinkLifetime);
            var deliveries = new List<WorkflowApprovalDelivery>();

            foreach (var name in asked.Channels)
            {
                try
                {
                    var channel = await channels.FindAsync(name, approval.ProjectId, cancellationToken);

                    if (channel == null)
                    {
                        _logger.Warning("Approval {ApprovalId}: there is no notification channel {Channel} in project {ProjectId}", approval.Id, name, approval.ProjectId);
                        continue;
                    }

                    // The addresses the message goes to, when they may be shown; otherwise the channel itself is the address.
                    var addresses = channel.Addresses?.Where(a => !string.IsNullOrWhiteSpace(a)).ToList() ?? [];
                    var address = addresses.Count > 0 ? string.Join(", ", addresses) : null;
                    var link = links.CreateUrl(approval.Id, name, address ?? name, expiresAt) ?? alerting.Value.BuildActionUrl("/workflows/approvals");

                    var result = await channel.SendAsync(new NotificationMessage
                    {
                        Title = asked.Title,
                        Body = asked.Message,
                        Category = "Approval",
                        Source = "WorkflowEngine",
                        Link = link,
                        Actions = [new NotificationAction("Open", link)],
                        ProjectId = approval.ProjectId,
                    }, cancellationToken);

                    if (result?.Success == true)
                        deliveries.Add(new WorkflowApprovalDelivery(name, address, DateTime.UtcNow));
                    else
                        _logger.Warning("Approval {ApprovalId} could not be sent to channel {Channel}: {Reason}", approval.Id, name, result?.Message);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.Warning(ex, "Approval {ApprovalId} could not be sent to channel {Channel}", approval.Id, name);
                }
            }

            if (deliveries.Count == 0)
                continue;

            // The run shows where it went. The engine sees the change by its time and keeps it.
            var input = WorkflowApprovals.WithDeliveries(asked, deliveries);
            var now = DateTime.UtcNow;

            await dbContext.WorkflowStepRuns.Where(s => s.Id == approval.Id && s.Status == WorkflowStepStatus.Running)
                                            .ExecuteUpdateAsync(s => s.SetProperty(r => r.Input, input).SetProperty(r => r.UpdatedAt, now), cancellationToken);
        }
    }
}
