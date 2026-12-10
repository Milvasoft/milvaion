using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Interfaces;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Milvaion.Application.Features.Workflows.TriggerWorkflow;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Triggers;

/// <summary>
/// How an event was handled.
/// </summary>
public enum FireOutcome
{
    /// <summary>A run was started.</summary>
    Started,

    /// <summary>The event was handled before.</summary>
    Duplicate,

    /// <summary>The condition was false.</summary>
    Filtered,

    /// <summary>The trigger started as many runs in the last minute as it may.</summary>
    RateLimited,

    /// <summary>The condition or the input could not be evaluated, or the run could not be started.</summary>
    Failed,
}

/// <summary>
/// How an event was handled, with the run or the error.
/// </summary>
public sealed record FireResult(FireOutcome Outcome, Guid? RunId = null, string Error = null)
{
    /// <summary>
    /// Whether the event is done with: a run started, or none was to start. A message can be acknowledged then.
    /// </summary>
    public bool IsHandled => Outcome is FireOutcome.Started or FireOutcome.Duplicate or FireOutcome.Filtered;
}

/// <summary>
/// Starts the run of an event: checks the condition, makes sure the event starts one run only, keeps the rate limit,
/// builds the input and triggers the workflow in the trigger's project.
/// </summary>
public sealed class EventTriggerFirer(IServiceScopeFactory scopeFactory,
                                     EventTriggerStore store,
                                     IProjectContext projectContext,
                                     TimeProvider timeProvider,
                                     ILogger<EventTriggerFirer> logger)
{
    /// <summary>
    /// Handles one event.
    /// </summary>
    /// <param name="trigger">The trigger.</param>
    /// <param name="config">Its settings.</param>
    /// <param name="event">The event, which the condition and the input template read as <c>input</c>.</param>
    /// <param name="key">What makes the event the same event (it starts one run only); null for events that cannot
    /// repeat, such as the answer of a check.</param>
    /// <param name="depth">How many flow triggers led to the event.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<FireResult> FireAsync(WorkflowTrigger trigger, EventTriggerConfig config, JsonNode @event, string key, int depth, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();

        bool met;
        JsonNode input = null;

        try
        {
            met = EventTriggerExpressions.IsTrue(config.Condition, @event, now);

            if (met)
                input = EventTriggerExpressions.BuildInput(config.InputTemplate, @event, now);
        }
        catch (FormatException ex)
        {
            return new FireResult(FireOutcome.Failed, Error: ex.Message);
        }

        if (!met)
        {
            // Not looked at again: a file or a mail that does not meet the condition would be evaluated on every check.
            if (key != null)
                await store.TryAddEventAsync(trigger.Id, key, cancellationToken);

            return new FireResult(FireOutcome.Filtered);
        }

        if (await store.RunsInLastMinuteAsync(trigger.Id, cancellationToken) >= trigger.RateLimitPerMinute)
            return new FireResult(FireOutcome.RateLimited, Error: $"It started {trigger.RateLimitPerMinute} runs in the last minute, as many as it may.");

        key ??= $"run:{Guid.CreateVersion7():N}";

        if (!await store.TryAddEventAsync(trigger.Id, key, cancellationToken))
            return new FireResult(FireOutcome.Duplicate);

        var started = false;

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();

            using var projectScope = projectContext.EnterProjectScope(trigger.ProjectId);

            var response = await scope.ServiceProvider.GetRequiredService<IMediator>().Send(new TriggerWorkflowCommand
            {
                WorkflowId = trigger.WorkflowId,
                Reason = $"{trigger.Kind} trigger '{trigger.Name}'",
                Input = input,
                TriggerId = trigger.Id,
                TriggerDepth = depth,
                ShouldLogActivity = false,
            }, cancellationToken);

            if (!response.IsSuccess)
                return new FireResult(FireOutcome.Failed, Error: response.Messages?.FirstOrDefault()?.Message ?? "The workflow could not be triggered.");

            started = true;

            await store.SetRunAsync(trigger.Id, key, response.Data.Id, CancellationToken.None);

            logger.LogDebug("Trigger {TriggerId} started run {RunId}", trigger.Id, response.Data.Id);

            return new FireResult(FireOutcome.Started, response.Data.Id);
        }
        finally
        {
            // Nothing was started, so the event is handled again next time.
            if (!started)
                await store.RemoveEventAsync(trigger.Id, key, CancellationToken.None);
        }
    }
}
