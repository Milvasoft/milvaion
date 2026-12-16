using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Execution;
using Milvaion.Domain.Enums;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Milvaion.Sdk.Domain.JsonModels;

namespace Milvaion.Application.Features.ExecutionLimits;

/// <summary>
/// A rate limit of the project.
/// </summary>
public sealed record RateLimitDto
{
    /// <summary>Id.</summary>
    public Guid Id { get; init; }

    /// <summary>Name jobs, steps and workers refer to.</summary>
    public string Name { get; init; }

    /// <summary>Units one window allows.</summary>
    public int Limit { get; init; }

    /// <summary>The window.</summary>
    public RateLimitWindow Window { get; init; }

    /// <summary>Whether each key value has its own budget.</summary>
    public bool PerKey { get; init; }

    /// <summary>What it protects.</summary>
    public string Description { get; init; }

    /// <summary>Jobs that name it.</summary>
    public int JobCount { get; set; }

    internal static RateLimitDto From(RateLimit l) => new()
    {
        Id = l.Id,
        Name = l.Name,
        Limit = l.Limit,
        Window = l.Window,
        PerKey = l.PerKey,
        Description = l.Description,
    };
}

/// <summary>
/// A shared concurrency group of the project.
/// </summary>
public sealed record ConcurrencyLimitDto
{
    /// <summary>Id.</summary>
    public Guid Id { get; init; }

    /// <summary>Name jobs and workflows refer to.</summary>
    public string Name { get; init; }

    /// <summary>Runs of the group that may be active at once.</summary>
    public int MaxRuns { get; init; }

    /// <summary>What it protects.</summary>
    public string Description { get; init; }

    /// <summary>Jobs and workflows that name it.</summary>
    public int UserCount { get; set; }

    internal static ConcurrencyLimitDto From(ConcurrencyLimit l) => new()
    {
        Id = l.Id,
        Name = l.Name,
        MaxRuns = l.MaxRuns,
        Description = l.Description,
    };
}

/// <summary>
/// The limits of the project.
/// </summary>
public sealed record ExecutionLimitsDto(List<RateLimitDto> RateLimits, List<ConcurrencyLimitDto> ConcurrencyLimits);

/// <summary>
/// Live state of a concurrency group: runs that hold a slot and runs that wait for one.
/// </summary>
public sealed record ConcurrencyGroupUsage(string Name, int Active, int Waiting, int MaxRuns);

/// <summary>
/// Live state of the limits of the project.
/// </summary>
public sealed record ExecutionLimitUsageDto(List<RateLimitUsage> RateLimits, List<ConcurrencyGroupUsage> ConcurrencyGroups, int WaitingRuns, DateTime At);

/// <summary>
/// Answer to a worker that asked for rate limit units.
/// </summary>
/// <param name="Allowed">Whether the units were spent.</param>
/// <param name="Reason">Why not.</param>
/// <param name="RetryAfterMs">How long to wait before asking again; 0 when allowed.</param>
public sealed record RateLimitConsumeDto(bool Allowed, string Reason, long RetryAfterMs);

/// <summary>
/// Lists the rate limits and concurrency groups of the current project.
/// </summary>
public record GetExecutionLimitsQuery : IQuery<ExecutionLimitsDto>;

/// <summary>
/// Units spent in the current windows and the slots of the concurrency groups, for the live view.
/// </summary>
public record GetExecutionLimitUsageQuery : IQuery<ExecutionLimitUsageDto>
{
    /// <summary>How many keys of a per-key limit to return; 10 when not given.</summary>
    public int? TopKeys { get; set; }
}

/// <summary>
/// Creates a rate limit, or changes the one with <see cref="Id"/>.
/// </summary>
public record SaveRateLimitCommand : ICommand<Guid>
{
    /// <summary>Id of the limit to change; null to create one.</summary>
    public Guid? Id { get; set; }

    /// <summary>Name: lower case letters, digits, '.', '_' or '-'.</summary>
    public string Name { get; set; }

    /// <summary>Units one window allows.</summary>
    public int Limit { get; set; }

    /// <summary>The window.</summary>
    public RateLimitWindow Window { get; set; } = RateLimitWindow.Minute;

    /// <summary>Whether each key value has its own budget.</summary>
    public bool PerKey { get; set; }

    /// <summary>What it protects.</summary>
    public string Description { get; set; }
}

/// <summary>
/// Creates a concurrency group, or changes the one with <see cref="Id"/>.
/// </summary>
public record SaveConcurrencyLimitCommand : ICommand<Guid>
{
    /// <summary>Id of the group to change; null to create one.</summary>
    public Guid? Id { get; set; }

    /// <summary>Name: lower case letters, digits, '.', '_' or '-'.</summary>
    public string Name { get; set; }

    /// <summary>Runs of the group that may be active at once.</summary>
    public int MaxRuns { get; set; } = 1;

    /// <summary>What it protects.</summary>
    public string Description { get; set; }
}

/// <summary>
/// Deletes a rate limit. Jobs that still name it run without it.
/// </summary>
public record DeleteRateLimitCommand : ICommand<Guid>
{
    /// <summary>Id of the limit.</summary>
    public Guid Id { get; set; }
}

/// <summary>
/// Deletes a concurrency group. Jobs and workflows that still name it are limited by their own keys only.
/// </summary>
public record DeleteConcurrencyLimitCommand : ICommand<Guid>
{
    /// <summary>Id of the group.</summary>
    public Guid Id { get; set; }
}

/// <summary>
/// Spends units of a rate limit for worker code: for example before each call to a rate limited API inside one job.
/// </summary>
public record ConsumeRateLimitCommand : ICommand<RateLimitConsumeDto>
{
    /// <summary>Name of the limit.</summary>
    public string Name { get; set; }

    /// <summary>Key value, for a per-key limit.</summary>
    public string Key { get; set; }

    /// <summary>Units to spend; 1 when not given.</summary>
    public int? Units { get; set; }
}

/// <summary>Validates <see cref="SaveRateLimitCommand"/>.</summary>
public sealed class SaveRateLimitCommandValidator : AbstractValidator<SaveRateLimitCommand>
{
    /// <inheritdoc cref="SaveRateLimitCommandValidator"/>
    public SaveRateLimitCommandValidator()
    {
        RuleFor(c => c).Must(c => RateLimitRules.Check(c.Name, c.Limit) == null).WithMessage(c => RateLimitRules.Check(c.Name, c.Limit));
        RuleFor(c => c.Window).IsInEnum();
        RuleFor(c => c.Description).MaximumLength(500);
    }
}

/// <summary>Validates <see cref="SaveConcurrencyLimitCommand"/>.</summary>
public sealed class SaveConcurrencyLimitCommandValidator : AbstractValidator<SaveConcurrencyLimitCommand>
{
    /// <inheritdoc cref="SaveConcurrencyLimitCommandValidator"/>
    public SaveConcurrencyLimitCommandValidator()
    {
        RuleFor(c => c.Name).Must(n => RateLimitRules.Normalize(n) is { } name && ExecutionControlValidation.NamePattern().IsMatch(name))
                            .WithMessage(ExecutionControlValidation.InvalidNameMessage);
        RuleFor(c => c.MaxRuns).InclusiveBetween(1, ExecutionControlValidation.MaxRunsLimit);
        RuleFor(c => c.Description).MaximumLength(500);
    }
}

/// <summary>Validates <see cref="ConsumeRateLimitCommand"/>.</summary>
public sealed class ConsumeRateLimitCommandValidator : AbstractValidator<ConsumeRateLimitCommand>
{
    /// <inheritdoc cref="ConsumeRateLimitCommandValidator"/>
    public ConsumeRateLimitCommandValidator()
    {
        RuleFor(c => c.Name).Must(n => RateLimitRules.Normalize(n) is { } name && ExecutionControlValidation.NamePattern().IsMatch(name))
                            .WithMessage(ExecutionControlValidation.InvalidNameMessage);
        RuleFor(c => c.Units).InclusiveBetween(1, ExecutionControlValidation.MaxUnits).When(c => c.Units != null);
        RuleFor(c => c.Key).MaximumLength(1000);
    }
}

/// <summary>
/// Handles <see cref="GetExecutionLimitsQuery"/>.
/// </summary>
public class GetExecutionLimitsQueryHandler(IMilvaionDbContextAccessor dbContextAccessor) : IInterceptable, IQueryHandler<GetExecutionLimitsQuery, ExecutionLimitsDto>
{
    /// <inheritdoc/>
    public async Task<Response<ExecutionLimitsDto>> Handle(GetExecutionLimitsQuery request, CancellationToken cancellationToken)
    {
        var db = dbContextAccessor.GetDbContext();

        var rateLimits = (await db.Set<RateLimit>().AsNoTracking().OrderBy(l => l.Name).ToListAsync(cancellationToken)).Select(RateLimitDto.From).ToList();
        var groups = (await db.Set<ConcurrencyLimit>().AsNoTracking().OrderBy(l => l.Name).ToListAsync(cancellationToken)).Select(ConcurrencyLimitDto.From).ToList();

        // Who uses what: jobs keep their rate limits as JSON, so the names are counted here.
        var jobLimits = await db.Set<ScheduledJob>().AsNoTracking()
                                                    .Where(j => j.RateLimits != null || j.ConcurrencyGroup != null)
                                                    .Select(j => new { j.RateLimits, j.ConcurrencyGroup })
                                                    .ToListAsync(cancellationToken);
        var workflowGroups = await db.Set<Workflow>().AsNoTracking()
                                                     .Where(w => w.ConcurrencyGroup != null)
                                                     .Select(w => w.ConcurrencyGroup)
                                                     .ToListAsync(cancellationToken);

        foreach (var limit in rateLimits)
            limit.JobCount = jobLimits.Count(j => j.RateLimits?.Any(u => RateLimitRules.Normalize(u?.Name) == limit.Name) == true);

        foreach (var group in groups)
            group.UserCount = jobLimits.Count(j => RateLimitRules.Normalize(j.ConcurrencyGroup) == group.Name)
                              + workflowGroups.Count(g => RateLimitRules.Normalize(g) == group.Name);

        return Response<ExecutionLimitsDto>.Success(new ExecutionLimitsDto(rateLimits, groups));
    }
}

/// <summary>
/// Handles <see cref="GetExecutionLimitUsageQuery"/>.
/// </summary>
public class GetExecutionLimitUsageQueryHandler(IMilvaionDbContextAccessor dbContextAccessor, IRateLimitCounters counters, IProjectContext projectContext) : IInterceptable, IQueryHandler<GetExecutionLimitUsageQuery, ExecutionLimitUsageDto>
{
    /// <inheritdoc/>
    public async Task<Response<ExecutionLimitUsageDto>> Handle(GetExecutionLimitUsageQuery request, CancellationToken cancellationToken)
    {
        if (projectContext?.Kind != ProjectScopeKind.Resolved)
            return Response<ExecutionLimitUsageDto>.Error(null, "Select a project first.");

        var projectId = projectContext.ProjectId;
        var db = dbContextAccessor.GetDbContext();
        var now = DateTime.UtcNow;

        var rateLimits = await db.Set<RateLimit>().AsNoTracking().OrderBy(l => l.Name).ToListAsync(cancellationToken);
        var groups = await db.Set<ConcurrencyLimit>().AsNoTracking().OrderBy(l => l.Name).ToListAsync(cancellationToken);

        var rateUsage = rateLimits.Count == 0 ? []
            : await counters.GetUsageAsync(projectId, [.. rateLimits.Select(l => (l.Name, l.Window, l.PerKey))], now, Math.Clamp(request.TopKeys ?? 10, 1, 100), cancellationToken);

        var groupUsage = new List<ConcurrencyGroupUsage>();

        foreach (var group in groups)
        {
            var scope = ConcurrencyRules.GroupScope(projectId, group.Name);

            var active = await db.Set<JobOccurrence>().CountAsync(o => o.ConcurrencyGroup == scope && o.HoldReason == null
                                                                      && (o.Status == JobOccurrenceStatus.Running || o.Status == JobOccurrenceStatus.Queued), cancellationToken)
                         + await db.Set<WorkflowRun>().CountAsync(r => r.ConcurrencyGroup == scope && r.Status == WorkflowStatus.Running, cancellationToken);
            var waiting = await db.Set<HeldDispatch>().CountAsync(h => h.GroupScope == scope, cancellationToken);

            groupUsage.Add(new ConcurrencyGroupUsage(group.Name, active, waiting, group.MaxRuns));
        }

        var waitingRuns = await db.Set<HeldDispatch>().CountAsync(h => h.ProjectId == projectId, cancellationToken);

        return Response<ExecutionLimitUsageDto>.Success(new ExecutionLimitUsageDto(rateUsage, groupUsage, waitingRuns, now));
    }
}

/// <summary>
/// Handles <see cref="SaveRateLimitCommand"/>.
/// </summary>
public record SaveRateLimitCommandHandler(IMilvaionRepositoryBase<RateLimit> Repository, IRateLimitSpender Spender, IProjectContext ProjectContext) : IInterceptable, ICommandHandler<SaveRateLimitCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(SaveRateLimitCommand request, CancellationToken cancellationToken)
    {
        var name = RateLimitRules.Normalize(request.Name);
        var id = request.Id;

        var taken = await Repository.GetFirstOrDefaultAsync(l => l.Name == name && (id == null || l.Id != id),
                                                            projection: l => new RateLimit { Id = l.Id },
                                                            cancellationToken: cancellationToken);

        if (taken != null)
            return Response<Guid>.Error(default, $"A rate limit named '{name}' already exists.");

        RateLimit limit;

        if (id is Guid existingId)
        {
            limit = await Repository.GetByIdAsync(existingId, cancellationToken: cancellationToken);

            if (limit == null)
                return Response<Guid>.Error(existingId, "Rate limit not found.");
        }
        else
        {
            limit = new RateLimit { Id = Guid.CreateVersion7() };
        }

        limit.Name = name;
        limit.Limit = request.Limit;
        limit.Window = request.Window;
        limit.PerKey = request.PerKey;
        limit.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();

        if (id == null)
            await Repository.AddAsync(limit, cancellationToken);
        else
            await Repository.UpdateAsync(limit, cancellationToken);

        if (ProjectContext?.Kind == ProjectScopeKind.Resolved)
            Spender.Invalidate(ProjectContext.ProjectId);

        return Response<Guid>.Success(limit.Id);
    }
}

/// <summary>
/// Handles <see cref="SaveConcurrencyLimitCommand"/>.
/// </summary>
public record SaveConcurrencyLimitCommandHandler(IMilvaionRepositoryBase<ConcurrencyLimit> Repository) : IInterceptable, ICommandHandler<SaveConcurrencyLimitCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(SaveConcurrencyLimitCommand request, CancellationToken cancellationToken)
    {
        var name = RateLimitRules.Normalize(request.Name);
        var id = request.Id;

        var taken = await Repository.GetFirstOrDefaultAsync(l => l.Name == name && (id == null || l.Id != id),
                                                            projection: l => new ConcurrencyLimit { Id = l.Id },
                                                            cancellationToken: cancellationToken);

        if (taken != null)
            return Response<Guid>.Error(default, $"A concurrency group named '{name}' already exists.");

        ConcurrencyLimit group;

        if (id is Guid existingId)
        {
            group = await Repository.GetByIdAsync(existingId, cancellationToken: cancellationToken);

            if (group == null)
                return Response<Guid>.Error(existingId, "Concurrency group not found.");
        }
        else
        {
            group = new ConcurrencyLimit { Id = Guid.CreateVersion7() };
        }

        group.Name = name;
        group.MaxRuns = request.MaxRuns;
        group.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();

        if (id == null)
            await Repository.AddAsync(group, cancellationToken);
        else
            await Repository.UpdateAsync(group, cancellationToken);

        return Response<Guid>.Success(group.Id);
    }
}

/// <summary>
/// Handles <see cref="DeleteRateLimitCommand"/>.
/// </summary>
public record DeleteRateLimitCommandHandler(IMilvaionRepositoryBase<RateLimit> Repository, IRateLimitSpender Spender, IProjectContext ProjectContext) : IInterceptable, ICommandHandler<DeleteRateLimitCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteRateLimitCommand request, CancellationToken cancellationToken)
    {
        var limit = await Repository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (limit == null)
            return Response<Guid>.Error(request.Id, "Rate limit not found.");

        await Repository.DeleteAsync(limit, cancellationToken: cancellationToken);

        if (ProjectContext?.Kind == ProjectScopeKind.Resolved)
            Spender.Invalidate(ProjectContext.ProjectId);

        return Response<Guid>.Success(request.Id);
    }
}

/// <summary>
/// Handles <see cref="DeleteConcurrencyLimitCommand"/>.
/// </summary>
public record DeleteConcurrencyLimitCommandHandler(IMilvaionRepositoryBase<ConcurrencyLimit> Repository) : IInterceptable, ICommandHandler<DeleteConcurrencyLimitCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteConcurrencyLimitCommand request, CancellationToken cancellationToken)
    {
        var group = await Repository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (group == null)
            return Response<Guid>.Error(request.Id, "Concurrency group not found.");

        await Repository.DeleteAsync(group, cancellationToken: cancellationToken);

        return Response<Guid>.Success(request.Id);
    }
}

/// <summary>
/// Handles <see cref="ConsumeRateLimitCommand"/>.
/// </summary>
public record ConsumeRateLimitCommandHandler(IRateLimitSpender Spender, IProjectContext ProjectContext) : IInterceptable, ICommandHandler<ConsumeRateLimitCommand, RateLimitConsumeDto>
{
    /// <inheritdoc/>
    public async Task<Response<RateLimitConsumeDto>> Handle(ConsumeRateLimitCommand request, CancellationToken cancellationToken)
    {
        if (ProjectContext?.Kind != ProjectScopeKind.Resolved)
            return Response<RateLimitConsumeDto>.Error(null, "Select a project first.");

        // The key comes from the worker as a value, not an expression.
        var use = new RateLimitUse { Name = request.Name, Key = request.Key, Units = request.Units ?? 1 };
        var decision = await Spender.TryConsumeAsync(ProjectContext.ProjectId, [use], null, "a worker", cancellationToken, literalKeys: true);

        var wait = decision.Allowed || decision.RetryAt is not DateTime at ? 0 : Math.Max(1, (long)(at - DateTime.UtcNow).TotalMilliseconds);

        return Response<RateLimitConsumeDto>.Success(new RateLimitConsumeDto(decision.Allowed, decision.Reason, wait));
    }
}
