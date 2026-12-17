using Asp.Versioning;
using Fulow.Application.Audit;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Ai;
using Fulow.Application.Utils.Attributes;
using Fulow.Domain;
using Fulow.Domain.Enums;
using Fulow.Infrastructure.Persistence.Context;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Milvasoft.Components.Rest.MilvaResponse;
using System.Security.Claims;

namespace Fulow.Api.Controllers;

/// <summary>The background agent of the project: its settings and rules, its investigations and the changes it proposes.</summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth(PermissionCatalog.AiAssistantManagement.Use)]
public class AiAgentController(FulowDbContext dbContext, IProjectContext projectContext, IAssistantTools tools, TimeProvider timeProvider, IAuditTrail audit) : ControllerBase
{
    /// <summary>A rule as the settings page shows it.</summary>
    public sealed record WatchDto(AgentEventType Event, bool IsEnabled, string Filter, int CooldownMinutes, int? QuietFrom, int? QuietTo);

    /// <summary>The settings and every rule, one per event type.</summary>
    public sealed record SettingsDto(bool IsEnabled, Guid? ConnectionId, decimal? DailyLimit, int? DigestHour, List<WatchDto> Watches, IReadOnlyList<string> Permissions);

    /// <summary>A proposal.</summary>
    public sealed record ProposalDto(Guid Id, string ToolName, string Arguments, string Reason, AgentProposalStatus Status, string Result, string DecidedBy, DateTime? DecidedAt, DateTime ExpiresAt);

    /// <summary>An investigation with its proposals.</summary>
    public sealed record TaskDto(Guid Id, AgentEventType Event, string Subject, int Count, AgentTaskStatus Status, string Summary, string Steps, DateTime CreatedAt, DateTime? FinishedAt, List<ProposalDto> Proposals);

    /// <summary>A decision on a proposal.</summary>
    public sealed record DecisionRequest(Guid Id, bool Apply);

    /// <summary>The settings of the background agent and its rules.</summary>
    [HttpGet("settings")]
    public async Task<Response<SettingsDto>> GetSettingsAsync(CancellationToken cancellation)
    {
        var setting = await dbContext.AgentSettings.AsNoTracking().FirstOrDefaultAsync(cancellation);
        var watches = await dbContext.AgentWatches.AsNoTracking().ToListAsync(cancellation);

        return Response<SettingsDto>.Success(new SettingsDto(setting?.IsEnabled ?? false, setting?.ConnectionId, setting?.DailyLimit, setting?.DigestHour, Watches(watches), Application.Features.Ai.Agent.AgentIdentity.Permissions));
    }

    /// <summary>Saves the settings and the rules.</summary>
    [HttpPut("settings")]
    [Auth(PermissionCatalog.AiAssistantManagement.ManageAgent)]
    public async Task<Response<SettingsDto>> SaveSettingsAsync(SettingsDto request, CancellationToken cancellation)
    {
        if (request == null)
            return Response<SettingsDto>.Error(default, "Send the settings.");

        if (request.DigestHour is < 0 or > 23 || request.DailyLimit < 0 || request.Watches?.Any(w => w.CooldownMinutes is < 1 or > 10_080 || w.QuietFrom is < 0 or > 23 || w.QuietTo is < 0 or > 23 || w.Filter?.Length > 200) == true)
            return Response<SettingsDto>.Error(default, "Hours are 0 to 23, the cooldown 1 to 10080 minutes, the filter at most 200 characters and the limit not negative.");

        if (request.ConnectionId is { } connectionId && !await dbContext.AiConnections.AnyAsync(c => c.Id == connectionId, cancellation))
            return Response<SettingsDto>.Error(default, "Choose an AI connection of this project.");

        if (request.IsEnabled && request.ConnectionId == null)
            return Response<SettingsDto>.Error(default, "Choose the AI connection the agent uses.");

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var setting = await dbContext.AgentSettings.AsTracking().FirstOrDefaultAsync(cancellation);

        if (setting == null)
        {
            setting = new AgentSetting { ProjectId = projectContext.ProjectId };
            dbContext.AgentSettings.Add(setting);
        }

        setting.IsEnabled = request.IsEnabled;
        setting.ConnectionId = request.ConnectionId;
        setting.DailyLimit = request.DailyLimit;
        setting.DigestHour = request.DigestHour;
        setting.UpdatedAt = now;

        var stored = await dbContext.AgentWatches.AsTracking().ToListAsync(cancellation);

        foreach (var watch in request.Watches ?? [])
        {
            var row = stored.FirstOrDefault(w => w.Event == watch.Event);

            if (row == null)
            {
                row = new AgentWatch { Id = Guid.CreateVersion7(), ProjectId = projectContext.ProjectId, Event = watch.Event };
                dbContext.AgentWatches.Add(row);
                stored.Add(row);
            }

            row.IsEnabled = watch.IsEnabled;
            row.Filter = string.IsNullOrWhiteSpace(watch.Filter) ? null : watch.Filter.Trim();
            row.CooldownMinutes = watch.CooldownMinutes;
            row.QuietFrom = watch.QuietFrom;
            row.QuietTo = watch.QuietTo;
            row.UpdatedAt = now;
        }

        await dbContext.SaveChangesAsync(cancellation);

        await audit.RecordAsync(new AuditRecord { Activity = UserActivity.UpdateAgentSettings, Request = request }, CancellationToken.None);

        return await GetSettingsAsync(cancellation);
    }

    /// <summary>The latest investigations, newest first, with their proposals.</summary>
    [HttpGet("tasks")]
    public async Task<Response<List<TaskDto>>> GetTasksAsync([FromQuery] int count = 50, CancellationToken cancellation = default)
    {
        var tasks = await dbContext.AgentTasks.AsNoTracking().OrderByDescending(t => t.CreatedAt).Take(Math.Clamp(count, 1, 200)).ToListAsync(cancellation);
        var ids = tasks.Select(t => t.Id).ToList();
        var proposals = (await dbContext.AgentProposals.AsNoTracking().Where(p => ids.Contains(p.TaskId)).OrderBy(p => p.CreatedAt).ToListAsync(cancellation)).ToLookup(p => p.TaskId);

        return Response<List<TaskDto>>.Success([.. tasks.Select(t => new TaskDto(t.Id, t.Event, t.Subject, t.Count, t.Status, t.Summary, t.Steps, t.CreatedAt, t.FinishedAt,
                                                                                    [.. proposals[t.Id].Select(p => new ProposalDto(p.Id, p.ToolName, p.Arguments, p.Reason, p.Status, p.Result, p.DecidedBy, p.DecidedAt, p.ExpiresAt))]))]);
    }

    /// <summary>
    /// Applies or rejects a proposal. Applying runs the tool with the arguments as the agent wrote them, as the signed-in
    /// user: the tool checks that user's permissions and the data as it is now. A proposal is decided once.
    /// </summary>
    [HttpPost("proposals/decision")]
    public async Task<Response<ProposalDto>> DecideAsync(DecisionRequest request, CancellationToken cancellation)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var user = User.FindFirstValue(ClaimTypes.Name) ?? "unknown";

        // One statement decides; a second decision finds nothing to change.
        var taken = await dbContext.AgentProposals.Where(p => p.Id == request.Id && p.Status == AgentProposalStatus.Pending && p.ExpiresAt > now)
                                   .ExecuteUpdateAsync(s => s.SetProperty(p => p.Status, request.Apply ? AgentProposalStatus.Applied : AgentProposalStatus.Rejected)
                                                             .SetProperty(p => p.DecidedBy, user)
                                                             .SetProperty(p => p.DecidedAt, now), cancellation);

        if (taken != 1)
            return Response<ProposalDto>.Error(default, "This proposal can no longer be decided: it was decided already or has expired.");

        var proposal = await dbContext.AgentProposals.AsTracking().FirstAsync(p => p.Id == request.Id, cancellation);

        if (request.Apply)
        {
            var known = tools.Tools.FirstOrDefault(t => t.Name == proposal.ToolName);
            var result = known == null || known.IsReadOnly
                ? new AssistantToolResult("This tool cannot be applied.", true)
                : await tools.InvokeAsync(proposal.ToolName, proposal.Arguments, cancellation);

            proposal.Status = result.IsError ? AgentProposalStatus.Failed : AgentProposalStatus.Applied;
            proposal.Result = result.Content?.Length > 4_000 ? result.Content[..4_000] : result.Content;

            await dbContext.SaveChangesAsync(CancellationToken.None);
        }

        await audit.RecordAsync(new AuditRecord
        {
            Activity = request.Apply ? UserActivity.ApplyAgentProposal : UserActivity.RejectAgentProposal,
            TargetId = proposal.Id.ToString(),
            Outcome = proposal.Status == AgentProposalStatus.Failed ? AuditOutcome.Failed : AuditOutcome.Success,
            Request = new { proposal.ToolName, proposal.Arguments },
            Reason = proposal.Status == AgentProposalStatus.Failed ? proposal.Result : null
        }, CancellationToken.None);

        return Response<ProposalDto>.Success(new ProposalDto(proposal.Id, proposal.ToolName, proposal.Arguments, proposal.Reason, proposal.Status, proposal.Result, proposal.DecidedBy, proposal.DecidedAt, proposal.ExpiresAt));
    }

    // Every event type has a rule; one never saved is off.
    private static List<WatchDto> Watches(List<AgentWatch> stored)
        => [.. Enum.GetValues<AgentEventType>().Where(e => e != AgentEventType.Digest).Select(e => stored.FirstOrDefault(w => w.Event == e) is { } w
                ? new WatchDto(e, w.IsEnabled, w.Filter, w.CooldownMinutes, w.QuietFrom, w.QuietTo)
                : new WatchDto(e, false, null, 60, null, null))];
}
