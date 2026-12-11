using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Interfaces;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Infrastructure.Services.Triggers.Sources;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Triggers;

/// <summary>
/// One check of a polling, mail or file trigger, by the instance that holds its lease.
/// </summary>
public sealed class EventTriggerChecker(EventTriggerFirer firer,
                                       EventTriggerStore store,
                                       HttpPollingSource httpSource,
                                       JobPollingSource jobSource,
                                       ImapMailSource mailSource,
                                       FileSourceFactory fileSources,
                                       TimeProvider timeProvider,
                                       ILogger<EventTriggerChecker> logger,
                                       ConnectorPollingSource connectorSource = null)
{
    /// <summary>
    /// How long a polling trigger waits for its job before it gives up on it.
    /// </summary>
    public static readonly TimeSpan MaxJobWait = TimeSpan.FromHours(1);

    /// <summary>
    /// Checks the trigger.
    /// </summary>
    /// <param name="trigger">The trigger, as claimed.</param>
    /// <param name="instanceId">The instance, which holds the lease.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>When it is due again.</returns>
    public async Task<DateTime> CheckAsync(WorkflowTrigger trigger, string instanceId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var interval = TimeSpan.FromSeconds(EventTriggerConfig.MinIntervalSeconds);

        try
        {
            switch (trigger.Kind)
            {
                case WorkflowTriggerKind.Polling:
                    var polling = EventTriggerConfig.Read<PollingTriggerConfig>(trigger.Config);
                    interval = TimeSpan.FromSeconds(polling.IntervalSeconds);
                    return await PollAsync(trigger, polling, instanceId, cancellationToken) ?? now + interval;

                case WorkflowTriggerKind.Email:
                    var email = EventTriggerConfig.Read<EmailTriggerConfig>(trigger.Config);
                    interval = TimeSpan.FromSeconds(email.IntervalSeconds);
                    await CheckMailAsync(trigger, email, instanceId, cancellationToken);
                    return now + interval;

                case WorkflowTriggerKind.File:
                    var file = EventTriggerConfig.Read<FileTriggerConfig>(trigger.Config);
                    interval = TimeSpan.FromSeconds(file.IntervalSeconds);
                    await CheckFilesAsync(trigger, file, instanceId, cancellationToken);
                    return now + interval;

                default:
                    return now + TimeSpan.FromHours(1);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is EventTriggerException or FormatException or JsonException)
        {
            await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange { Error = ex.Message }, CancellationToken.None);

            return now + interval;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Event trigger {TriggerId} could not be checked", trigger.Id);

            await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange { Error = $"The check failed: {ex.Message}" }, CancellationToken.None);

            return now + interval;
        }
    }

    /// <summary>
    /// The watermark of a polling trigger after an event, and whether the event is new: null when it has no dedupe key.
    /// </summary>
    /// <exception cref="FormatException">The key cannot be evaluated.</exception>
    public static (bool IsNew, string Watermark) NewValue(PollingTriggerConfig config, JsonNode @event, string watermark, DateTimeOffset now)
    {
        if (config.DedupeKey == null)
            return (true, watermark);

        var value = EventTriggerExpressions.ValueOf(config.DedupeKey, @event, now, "dedupeKey");

        if (value is { Length: > EventTriggerStore.MaxErrorLength })
            value = EventTriggerExpressions.Key("value", value);

        return (value != watermark, value);
    }

    private async Task<DateTime?> PollAsync(WorkflowTrigger trigger, PollingTriggerConfig config, string instanceId, CancellationToken cancellationToken)
    {
        JsonNode @event;

        if (config.Source == "connector")
        {
            await PollConnectorAsync(trigger, config, instanceId, cancellationToken);
            return null;
        }

        if (config.Source == "job")
        {
            var pending = JobPollingSource.ReadState(trigger.RuntimeState);
            var now = timeProvider.GetUtcNow().UtcDateTime;

            if (pending == null)
            {
                var occurrenceId = await jobSource.StartAsync(trigger, config.JobId.Value, cancellationToken);

                await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange
                {
                    Checked = false,
                    ClearError = false,
                    SetRuntimeState = true,
                    RuntimeState = JobPollingSource.WriteState(new JobPollingSource.PendingJob(occurrenceId, now)),
                }, cancellationToken);

                // Its result is looked at soon, not after a whole interval.
                return now + TimeSpan.FromSeconds(EventTriggerConfig.MinIntervalSeconds);
            }

            try
            {
                @event = await jobSource.ReadAsync(pending.OccurrenceId, cancellationToken);
            }
            catch (EventTriggerException ex)
            {
                await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange { Error = ex.Message, SetRuntimeState = true }, cancellationToken);
                return null;
            }

            if (@event == null)
            {
                if (now - pending.StartedAt < MaxJobWait)
                    return now + TimeSpan.FromSeconds(EventTriggerConfig.MinIntervalSeconds);

                await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange
                {
                    Error = $"The job did not end within {MaxJobWait.TotalMinutes} minutes; it is not waited for any more.",
                    SetRuntimeState = true,
                }, cancellationToken);

                return null;
            }
        }
        else
        {
            @event = await httpSource.RequestAsync(trigger, config.Http, cancellationToken);
        }

        string error = null;
        var watermark = trigger.Watermark;
        var at = timeProvider.GetUtcNow();

        try
        {
            var (isNew, value) = NewValue(config, @event, trigger.Watermark, at);

            if (isNew)
            {
                var result = await firer.FireAsync(trigger, config, @event, key: null, depth: 0, cancellationToken);

                error = result.Error;

                // A value is used up only once it was handled; otherwise it is tried again next time.
                if (result.IsHandled)
                    watermark = value;
            }
        }
        catch (FormatException ex)
        {
            error = ex.Message;
        }

        await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange
        {
            Error = error,
            SetWatermark = config.DedupeKey != null,
            Watermark = watermark,
            SetRuntimeState = config.Source == "job",
            RuntimeState = null,
        }, cancellationToken);

        return null;
    }

    /// <summary>
    /// Value of the watermark once the first check noted the items that were there.
    /// </summary>
    public const string SeededWatermark = "seeded";

    private async Task PollConnectorAsync(WorkflowTrigger trigger, PollingTriggerConfig config, string instanceId, CancellationToken cancellationToken)
    {
        var items = await (connectorSource ?? throw new EventTriggerException("This server cannot call connectors.")).ListAsync(trigger, config.Connector, cancellationToken);

        // The first check only notes what is there: what came before the trigger is not new.
        if (trigger.Watermark == null)
        {
            foreach (var item in items)
                await store.TryAddEventAsync(trigger.Id, item.Id, cancellationToken);

            await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange { SetWatermark = true, Watermark = SeededWatermark }, cancellationToken);
            return;
        }

        var seen = await store.SeenAsync(trigger.Id, [.. items.Select(i => i.Id)], cancellationToken);

        // Lists are newest first; the oldest new item starts first.
        var fresh = items.Where(i => !seen.Contains(i.Id)).DistinctBy(i => i.Id).Reverse().Take(ConnectorProbeConfig.MaxRunsPerCheck).ToList();

        string error = null;

        foreach (var item in fresh)
        {
            var result = await firer.FireAsync(trigger, config, item.Event, item.Id, depth: 0, cancellationToken);

            if (!result.IsHandled)
            {
                error = result.Error;

                if (result.Outcome == FireOutcome.RateLimited)
                    break;
            }
        }

        await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange { Error = error }, cancellationToken);
    }

    private async Task CheckMailAsync(WorkflowTrigger trigger, EmailTriggerConfig config, string instanceId, CancellationToken cancellationToken)
    {
        await using var session = await mailSource.OpenAsync(trigger, config, readOnly: false, cancellationToken);

        var (items, folderWatermark) = await mailSource.ReadAsync(session, config, trigger.Watermark, config.MaxMessagesPerCheck, newest: false, cancellationToken);

        // Read up to here; a mail whose run could not be started stops it, so it is read again next time.
        var watermark = items.Count == 0 ? folderWatermark : trigger.Watermark;
        var (validity, _) = ImapMailSource.ParseWatermark(folderWatermark);
        string error = null;

        foreach (var item in items)
        {
            var result = await firer.FireAsync(trigger, config, item.Event, item.Key, depth: 0, cancellationToken);

            if (!result.IsHandled)
            {
                error = result.Error;
                break;
            }

            if (result.Outcome is FireOutcome.Started or FireOutcome.Duplicate)
            {
                try
                {
                    await mailSource.AfterAsync(session, config, item.Uid, cancellationToken);
                }
                catch (EventTriggerException ex)
                {
                    error = ex.Message;
                }
            }

            watermark = ImapMailSource.FormatWatermark(validity, item.Uid.Id);
        }

        await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange { Error = error, SetWatermark = true, Watermark = watermark }, cancellationToken);
    }

    private async Task CheckFilesAsync(WorkflowTrigger trigger, FileTriggerConfig config, string instanceId, CancellationToken cancellationToken)
    {
        await using var source = await fileSources.OpenAsync(trigger, config, cancellationToken);

        var files = await source.ListAsync(cancellationToken);
        var seen = await store.SeenAsync(trigger.Id, [.. files.Select(f => f.Key)], cancellationToken);

        string error = null;
        var started = 0;

        foreach (var file in files.Where(f => !seen.Contains(f.Key)).Take(config.MaxFilesPerCheck))
        {
            var result = await firer.FireAsync(trigger, config, source.ToEvent(file), file.Key, depth: 0, cancellationToken);

            if (result.Outcome == FireOutcome.Started)
            {
                started++;

                try
                {
                    await source.AfterAsync(file, cancellationToken);
                }
                catch (EventTriggerException ex)
                {
                    error = ex.Message;
                }
            }
            else if (!result.IsHandled)
            {
                error = result.Error;

                if (result.Outcome == FireOutcome.RateLimited)
                    break;
            }
        }

        logger.LogDebug("File trigger {TriggerId} found {Count} files and started {Started} runs", trigger.Id, files.Count, started);

        await store.SaveStateAsync(trigger.Id, instanceId, new TriggerStateChange { Error = error }, cancellationToken);
    }
}
