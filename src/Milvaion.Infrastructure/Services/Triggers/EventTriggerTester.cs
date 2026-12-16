using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Application.Dtos.WorkflowDtos;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Infrastructure.Persistence.Context;
using Milvaion.Infrastructure.Services.Triggers.Sources;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Triggers;

/// <summary>
/// Tries the settings of an event trigger: reaches its source, looks at a few events and evaluates the condition and the
/// input on them. Nothing is started, acknowledged, marked, moved or deleted.
/// </summary>
public sealed class EventTriggerTester(IServiceScopeFactory scopeFactory,
                                      HttpPollingSource httpSource,
                                      JobPollingSource jobSource,
                                      ImapMailSource mailSource,
                                      FileSourceFactory fileSources,
                                      QueueConsumerFactory consumers,
                                      TimeProvider timeProvider,
                                      ConnectorPollingSource connectorSource = null) : IEventTriggerTester
{
    private const int _sampleSize = 3;

    /// <inheritdoc/>
    public async Task<WorkflowTriggerTestDto> TestAsync(WorkflowTrigger trigger, EventTriggerConfig config, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));

        try
        {
            return config switch
            {
                FlowTriggerConfig flow => await TestFlowAsync(trigger, flow, timeout.Token),
                PollingTriggerConfig polling => await TestPollingAsync(trigger, polling, timeout.Token),
                EmailTriggerConfig email => await TestMailAsync(trigger, email, timeout.Token),
                FileTriggerConfig file => await TestFilesAsync(trigger, file, timeout.Token),
                QueueTriggerConfig queue => await TestQueueAsync(trigger, queue, timeout.Token),
                DatabaseTriggerConfig database => await TestQueueAsync(trigger, database, timeout.Token),
                WebSocketTriggerConfig webSocket => await TestWebSocketAsync(trigger, webSocket, timeout.Token),
                _ => new WorkflowTriggerTestDto { Message = "A webhook is tried by posting to its address." },
            };
        }
        catch (EventTriggerException ex)
        {
            return new WorkflowTriggerTestDto { Message = ex.Message };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new WorkflowTriggerTestDto { Message = "The source did not answer within 60 seconds." };
        }
    }

    /// <summary>
    /// What a run would get for an event.
    /// </summary>
    public static WorkflowTriggerTestEventDto Evaluate(EventTriggerConfig config, JsonNode @event, DateTimeOffset now)
    {
        var result = new WorkflowTriggerTestEventDto { Event = @event };

        try
        {
            result.ConditionMet = EventTriggerExpressions.IsTrue(config.Condition, @event, now);

            if (result.ConditionMet)
                result.Input = EventTriggerExpressions.BuildInput(config.InputTemplate, @event, now);
        }
        catch (FormatException ex)
        {
            result.Error = ex.Message;
        }

        return result;
    }

    private WorkflowTriggerTestDto Result(EventTriggerConfig config, string message, IEnumerable<JsonNode> events)
    {
        var now = timeProvider.GetUtcNow();

        return new WorkflowTriggerTestDto { Success = true, Message = message, Events = [.. events.Select(e => Evaluate(config, e, now))] };
    }

    private async Task<WorkflowTriggerTestDto> TestFlowAsync(WorkflowTrigger trigger, FlowTriggerConfig config, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();
        var sourceId = config.SourceId;

        FlowEnd end = null;

        if (config.SourceType == "job")
        {
            var occurrence = await dbContext.JobOccurrences.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                            .Where(o => o.JobId == sourceId && o.ProjectId == trigger.ProjectId && o.EndTime != null)
                                            .OrderByDescending(o => o.EndTime)
                                            .Select(o => new { o.Id, o.JobId, o.JobDisplayName, o.JobName, o.Status, o.Result, o.Exception, o.StartTime, o.EndTime, o.DurationMs, o.ProjectId })
                                            .FirstOrDefaultAsync(cancellationToken);

            if (occurrence != null && FlowTriggerEvents.StateOf(occurrence.Status) is string state)
                end = new FlowEnd("job", occurrence.JobId, occurrence.JobDisplayName ?? occurrence.JobName, occurrence.Id, occurrence.Status.ToString(), state,
                                  FlowTriggerEvents.ParseResult(occurrence.Result), occurrence.Exception, occurrence.StartTime, occurrence.EndTime, occurrence.DurationMs, 0, occurrence.ProjectId);
        }
        else
        {
            var run = await dbContext.WorkflowRuns.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                     .Include(r => r.Workflow)
                                     .Include(r => r.StepOccurrences)
                                     .AsSplitQuery()
                                     .Where(r => r.WorkflowId == sourceId && r.ProjectId == trigger.ProjectId && r.EndTime != null)
                                     .OrderByDescending(r => r.EndTime)
                                     .FirstOrDefaultAsync(cancellationToken);

            if (run != null && FlowTriggerEvents.StateOf(run.Status, run.Error) is string state)
                end = new FlowEnd("workflow", run.WorkflowId, run.Workflow?.Name, run.Id, run.Status.ToString(), state,
                                  FlowTriggerDispatcher.ResultsOf(run), run.Error, run.StartTime, run.EndTime, run.DurationMs, run.TriggerDepth, run.ProjectId);
        }

        if (end == null)
            return new WorkflowTriggerTestDto { Success = true, Message = $"The {config.SourceType} has not ended yet, so there is nothing to try the condition on." };

        var matches = FlowTriggerEvents.Matches(config, end);

        return Result(config,
                      matches
                          ? $"Its last end ({end.State}) would start a run if the condition is true."
                          : $"Its last end ({end.State}) is not one of the states chosen; it would not start a run.",
                      [FlowTriggerEvents.ToEvent(end)]);
    }

    private async Task<WorkflowTriggerTestDto> TestPollingAsync(WorkflowTrigger trigger, PollingTriggerConfig config, CancellationToken cancellationToken)
    {
        if (config.Source == "job")
        {
            var last = await jobSource.LastAsync(config.JobId.Value, trigger.ProjectId, cancellationToken);

            return last == null
                ? new WorkflowTriggerTestDto { Success = true, Message = "The job runs on every check. It has not ended yet, so there is no result to try the condition on." }
                : Result(config, "The job runs on every check; this is its last result. The job was not run for the test.", [last]);
        }

        if (config.Source == "connector")
        {
            var items = await (connectorSource ?? throw new EventTriggerException("This server cannot call connectors.")).ListAsync(trigger, config.Connector, cancellationToken);

            return Result(config,
                          $"The action listed {items.Count} item(s); the first {Math.Min(items.Count, _sampleSize)} are shown. The first check of the trigger only notes them; items that come later start runs.",
                          items.Take(_sampleSize).Select(i => (JsonNode)i.Event));
        }

        var @event = await httpSource.RequestAsync(trigger, config.Http, cancellationToken);
        var message = $"The request was answered with {(int?)@event["response"]?["status"]}.";

        if (config.DedupeKey != null)
        {
            try
            {
                var (_, value) = EventTriggerChecker.NewValue(config, @event, null, timeProvider.GetUtcNow());
                message += $" Its dedupe key is {value ?? "null"}{(trigger.Watermark != null ? $"; the last one handled was {trigger.Watermark}" : string.Empty)}.";
            }
            catch (FormatException ex)
            {
                message += $" The dedupe key cannot be evaluated: {ex.Message}";
            }
        }

        return Result(config, message, [@event]);
    }

    private async Task<WorkflowTriggerTestDto> TestMailAsync(WorkflowTrigger trigger, EmailTriggerConfig config, CancellationToken cancellationToken)
    {
        await using var session = await mailSource.OpenAsync(trigger, config, readOnly: true, cancellationToken);

        var (items, _) = await mailSource.ReadAsync(session, config, null, _sampleSize, newest: true, cancellationToken);

        return Result(config,
                      $"Signed in and opened '{session.Folder.FullName}' ({session.Folder.Count} mail). {items.Count} matching mail looked at, newest last; none were marked or moved.",
                      items.Select(i => (JsonNode)i.Event));
    }

    private async Task<WorkflowTriggerTestDto> TestFilesAsync(WorkflowTrigger trigger, FileTriggerConfig config, CancellationToken cancellationToken)
    {
        await using var source = await fileSources.OpenAsync(trigger, config, cancellationToken);

        var files = await source.ListAsync(cancellationToken);

        return Result(config,
                      $"{files.Count} file(s) match the pattern; the newest {Math.Min(files.Count, _sampleSize)} are shown. Files already handled are not started again.",
                      files.TakeLast(_sampleSize).Select(f => (JsonNode)source.ToEvent(f)));
    }

    private async Task<WorkflowTriggerTestDto> TestWebSocketAsync(WorkflowTrigger trigger, WebSocketTriggerConfig config, CancellationToken cancellationToken)
    {
        await using var consumer = await consumers.CreateAsync(trigger, config, cancellationToken);

        var (description, _) = await consumer.DescribeAsync(_sampleSize, cancellationToken);

        // A WebSocket shows what it sends: the messages of a few seconds.
        var messages = await consumer.ReceiveAsync(_sampleSize, TimeSpan.FromSeconds(5), cancellationToken);
        var receivedAt = timeProvider.GetUtcNow().UtcDateTime;

        return Result(config,
                      $"{description} {messages.Count} message(s) arrived in 5 seconds; no run was started.",
                      messages.Select(m => (JsonNode)QueueConsumerFactory.ToEvent(m, config, receivedAt)));
    }

    private async Task<WorkflowTriggerTestDto> TestQueueAsync(WorkflowTrigger trigger, IStreamTriggerConfig config, CancellationToken cancellationToken)
    {
        await using var consumer = await consumers.CreateAsync(trigger, config, cancellationToken);

        var (description, sample) = await consumer.DescribeAsync(_sampleSize, cancellationToken);
        var receivedAt = timeProvider.GetUtcNow().UtcDateTime;

        var events = sample.Count == 0
            ? []
            : config.Mode == "batch"
                ? [QueueConsumerFactory.ToBatchEvent(sample, config, receivedAt)]
                : sample.Select(m => (JsonNode)QueueConsumerFactory.ToEvent(m, config, receivedAt)).ToList();

        return Result((EventTriggerConfig)config, $"{description} {(config is DatabaseTriggerConfig ? "Nothing was made or read." : "No message was taken.")}", events);
    }
}
