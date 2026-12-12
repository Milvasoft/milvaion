using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Milvasoft.Milvaion.Sdk.Utils;
using Milvasoft.Core.Abstractions;
using System.Threading.Channels;

namespace Milvaion.Infrastructure.Services.IssueTracking;

/// <summary>
/// Work for Jira that must not hold up the code that caused it: opening the issue of a stored failure, and commenting on
/// and closing the issues of resolved failures. One at a time, so two failures of one job do not open two issues.
/// </summary>
public sealed class IssueTrackerQueue
{
    private readonly Channel<Item> _items = Channel.CreateBounded<Item>(new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    /// <summary>One piece of work.</summary>
    /// <param name="ProjectId">Project of a stored failure; 0 for resolved failures, whose projects are looked up.</param>
    /// <param name="FailedOccurrenceIds">The failures.</param>
    /// <param name="Resolved">Whether they were resolved (else one was stored).</param>
    /// <param name="NotBefore">When the work may start: a resolution is read after the request that made it is saved.</param>
    public sealed record Item(int ProjectId, IReadOnlyCollection<Guid> FailedOccurrenceIds, bool Resolved, DateTime NotBefore);

    /// <summary>A failure was stored.</summary>
    public void FailureStored(int projectId, Guid failedOccurrenceId)
        => _items.Writer.TryWrite(new Item(projectId, [failedOccurrenceId], false, DateTime.UtcNow));

    /// <summary>Failures were resolved.</summary>
    public void FailuresResolved(IReadOnlyCollection<Guid> failedOccurrenceIds)
    {
        if (failedOccurrenceIds.Count > 0)
            _items.Writer.TryWrite(new Item(0, [.. failedOccurrenceIds], true, DateTime.UtcNow.AddSeconds(3)));
    }

    internal ChannelReader<Item> Reader => _items.Reader;
}

/// <summary>
/// Works through <see cref="IssueTrackerQueue"/>. A failed call is kept on the issue as its last error and not retried
/// here; the Open in Jira button tries again.
/// </summary>
public sealed class IssueTrackerWorker(IssueTrackerQueue queue, IServiceScopeFactory scopeFactory, ILoggerFactory loggerFactory) : BackgroundService
{
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<IssueTrackerWorker>();

    /// <inheritdoc/>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var item in queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                var wait = item.NotBefore - DateTime.UtcNow;

                if (wait > TimeSpan.Zero)
                    await Task.Delay(wait, stoppingToken);

                await using var scope = scopeFactory.CreateAsyncScope();
                var tracker = scope.ServiceProvider.GetRequiredService<IssueTracker>();

                if (item.Resolved)
                    await tracker.CommentOnResolvedAsync(item.FailedOccurrenceIds, stoppingToken);
                else
                    await tracker.AutoOpenAsync(item.ProjectId, item.FailedOccurrenceIds.First(), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.Warning(ex, "Jira issue work failed: {Message}", ex.Message);
            }
        }
    }
}
