using Microsoft.Extensions.Logging;
using Milvaion.Application.Execution;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Messaging;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Helpers;
using Milvasoft.Milvaion.Sdk.Utils;

namespace Milvaion.Infrastructure.Services.Execution;

/// <summary>
/// Puts the execution gate in front of the message transport. Every path that sends a run to a worker (the dispatcher,
/// manual triggers, workflow steps, retries) goes through <see cref="IJobPublisher"/>, so all of them honour concurrency
/// keys, groups and rate limits. A job that uses none of them is handed to the transport untouched.
/// </summary>
public sealed class GatedJobPublisher(IJobPublisher inner,
                                      IExecutionGate gate,
                                      IJobCancellationService cancellation,
                                      ILoggerFactory loggerFactory) : IJobPublisher
{
    private readonly IJobPublisher _inner = inner;
    private readonly IExecutionGate _gate = gate;
    private readonly IJobCancellationService _cancellation = cancellation;
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<GatedJobPublisher>();

    /// <summary>
    /// The transport behind the gate. The release service sends admitted runs through it.
    /// </summary>
    internal IJobPublisher Inner => _inner;

    /// <inheritdoc/>
    /// <remarks>
    /// A run that waits, is skipped or is cancelled by the gate counts as handled (true): its occurrence already says what
    /// happened, and a dispatch retry would only ask the gate again.
    /// </remarks>
    public async Task<bool> PublishJobAsync(ScheduledJob job, Guid occurrenceId, CancellationToken cancellationToken = default)
    {
        if (!ConcurrencyRules.UsesGate(job))
            return await _inner.PublishJobAsync(job, occurrenceId, cancellationToken);

        var result = await _gate.EnterAsync(job, occurrenceId, fromHold: false, cancellationToken);

        if (!result.Sends)
            return true;

        return await SendAdmittedAsync(job, occurrenceId, result, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<int> PublishBatchAsync(Dictionary<ScheduledJob, Guid> jobsWithOccurrence, CancellationToken cancellationToken = default)
    {
        var count = 0;

        foreach (var (job, occurrenceId) in jobsWithOccurrence)
            if (await PublishJobAsync(job, occurrenceId, cancellationToken))
                count++;

        return count;
    }

    /// <inheritdoc/>
    public Task<uint> GetQueueMessageCountAsync(string routingPattern, CancellationToken cancellationToken = default) => _inner.GetQueueMessageCountAsync(routingPattern, cancellationToken);

    /// <summary>
    /// Cancels the runs the gate named and sends the admitted run. A run that cannot be published goes back to waiting.
    /// </summary>
    internal async Task<bool> SendAdmittedAsync(ScheduledJob job, Guid occurrenceId, GateResult result, CancellationToken cancellationToken)
    {
        foreach (var victim in result.ToCancel ?? [])
        {
            try
            {
                await _cancellation.PublishCancellationAsync(victim.Id, victim.JobId, victim.Id, $"A newer run of the same concurrency key started ({occurrenceId}).", cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.Warning(ex, "Could not cancel run {OccurrenceId} for CancelInProgress", victim.Id);
            }
        }

        if (await _inner.PublishJobAsync(job, occurrenceId, cancellationToken))
            return true;

        // Admitted but not sent: back to the waiting list, so the slot it took is not lost.
        await _gate.RequeueAsync(job, occurrenceId, "Waiting: the message broker did not accept the run, it is tried again shortly.", cancellationToken);

        return true;
    }
}
