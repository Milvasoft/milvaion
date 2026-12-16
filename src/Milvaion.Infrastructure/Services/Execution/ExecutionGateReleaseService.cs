using Microsoft.Extensions.Logging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Milvaion.Application.Execution;
using Milvaion.Application.Interfaces.Messaging;
using Milvaion.Domain;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Helpers;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Execution;

/// <summary>
/// Settings of the execution gate.
/// </summary>
public class ExecutionGateOptions
{
    /// <summary>
    /// Configuration section.
    /// </summary>
    public const string SectionKey = "MilvaionConfig:ExecutionGate";

    /// <summary>
    /// How often waiting runs are looked at, in milliseconds.
    /// </summary>
    public int ReleaseIntervalMs { get; set; } = 1000;

    /// <summary>
    /// Waiting runs looked at in one pass.
    /// </summary>
    public int BatchSize { get; set; } = 500;
}

/// <summary>
/// Sends waiting runs when their concurrency slot or rate limit window frees, oldest first (round-robin between keys for
/// <see cref="ConcurrentExecutionPolicy.GroupRoundRobin"/>). Several API instances may run it: the gate claims each run
/// under the lock of its scope, so a run is never sent twice.
/// </summary>
public sealed class ExecutionGateReleaseService(IServiceScopeFactory scopeFactory,
                                                IExecutionGate gate,
                                                IJobPublisher publisher,
                                                IOptions<ExecutionGateOptions> options,
                                                ILoggerFactory loggerFactory) : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory = scopeFactory;
    private readonly IExecutionGate _gate = gate;
    private readonly GatedJobPublisher _publisher = publisher as GatedJobPublisher;
    private readonly ExecutionGateOptions _options = options.Value;
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<ExecutionGateReleaseService>();

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_publisher == null)
            return;

        var interval = TimeSpan.FromMilliseconds(Math.Max(100, _options.ReleaseIntervalMs));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ReleaseOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.Warning(ex, "Releasing waiting runs failed; trying again");
            }

            try
            {
                await Task.Delay(interval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// One pass over the waiting runs. Returns how many were sent.
    /// </summary>
    internal async Task<int> ReleaseOnceAsync(CancellationToken cancellationToken)
    {
        List<HeldDispatch> waiting;

        await using (var scope = _scopeFactory.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();
            var now = DateTime.UtcNow;

            waiting = await db.HeldDispatches.IgnoreQueryFilters()
                              .AsNoTracking()
                              .Where(h => h.ReleaseAfter <= now)
                              .OrderBy(h => h.CreatedAt)
                              .Take(Math.Max(1, _options.BatchSize))
                              .ToListAsync(cancellationToken);
        }

        if (waiting.Count == 0)
            return 0;

        var ordered = ConcurrencyRules.ReleaseOrder(waiting, h => h.Scope ?? h.JobId.ToString(), h => h.CreatedAt, h => h.Policy == ConcurrentExecutionPolicy.GroupRoundRobin);

        // A scope or group that kept one run back keeps the later ones back too in this pass: no need to ask again.
        var full = new HashSet<string>(StringComparer.Ordinal);
        var sent = 0;

        foreach (var held in ordered)
        {
            if (cancellationToken.IsCancellationRequested)
                break;

            if ((held.Scope != null && full.Contains(held.Scope)) || (held.GroupScope != null && full.Contains(held.GroupScope)))
                continue;

            ScheduledJob job;

            try
            {
                job = JsonSerializer.Deserialize<ScheduledJob>(held.Job, ExecutionGate.JobJson);
            }
            catch (JsonException ex)
            {
                _logger.Warning(ex, "Waiting run {OccurrenceId} has a job that cannot be read; it is dropped from the waiting list", held.OccurrenceId);
                await DropAsync(held.OccurrenceId, cancellationToken);
                continue;
            }

            var result = await _gate.EnterAsync(job, held.OccurrenceId, fromHold: true, cancellationToken);

            if (result.Gone)
                continue;

            if (!result.Sends)
            {
                if (result.Verdict == GateVerdict.Hold)
                {
                    if (held.Scope != null)
                        full.Add(held.Scope);

                    if (held.GroupScope != null && result.Reason?.Contains("group", StringComparison.OrdinalIgnoreCase) == true)
                        full.Add(held.GroupScope);
                }

                continue;
            }

            await _publisher.SendAdmittedAsync(job, held.OccurrenceId, result, cancellationToken);
            sent++;
        }

        if (sent > 0)
            _logger.Debug("Released {Count} waiting run(s)", sent);

        return sent;
    }

    private async Task DropAsync(Guid occurrenceId, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        await db.HeldDispatches.Where(h => h.OccurrenceId == occurrenceId).ExecuteDeleteAsync(cancellationToken);
        await db.JobOccurrences.Where(o => o.Id == occurrenceId && o.Status == JobOccurrenceStatus.Queued)
                .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, JobOccurrenceStatus.Failed)
                                          .SetProperty(o => o.HoldReason, (string)null)
                                          .SetProperty(o => o.Exception, "The waiting run could not be read back and was not sent.")
                                          .SetProperty(o => o.EndTime, DateTime.UtcNow), cancellationToken);
    }
}
