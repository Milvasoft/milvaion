using FluentValidation;
using Milvaion.Application.Execution;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Workflows;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;
using Milvasoft.DataAccess.EfCore.Utils;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows.WorkflowEvents;

/// <summary>
/// Sends an event to the WaitForEvent nodes of the current project that wait for it.
/// </summary>
public record SendWorkflowEventCommand : ICommand<int>
{
    /// <summary>
    /// Largest payload, in characters of its JSON.
    /// </summary>
    public const int MaxPayloadLength = 256 * 1024;

    /// <summary>
    /// Name of the event.
    /// </summary>
    public string EventName { get; set; }

    /// <summary>
    /// Correlation. A node with a correlation gets only events with the same one; a node without one gets every event of
    /// the name.
    /// </summary>
    public string Correlation { get; set; }

    /// <summary>
    /// What the nodes return as their result.
    /// </summary>
    [LogMasked]
    public JsonNode Payload { get; set; }

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(SendWorkflowEventCommand)} {{ EventName = {EventName} }}";
}

/// <summary>
/// Validator for <see cref="SendWorkflowEventCommand"/>.
/// </summary>
public sealed class SendWorkflowEventCommandValidator : AbstractValidator<SendWorkflowEventCommand>
{
    /// <inheritdoc cref="SendWorkflowEventCommandValidator"/>
    public SendWorkflowEventCommandValidator()
    {
        RuleFor(x => x.EventName).NotEmpty().MaximumLength(100);
        RuleFor(x => x.Correlation).MaximumLength(200);
        RuleFor(x => x.Payload).Must(p => p == null || p.ToJsonString().Length <= SendWorkflowEventCommand.MaxPayloadLength).WithMessage($"Payload: It must be at most {SendWorkflowEventCommand.MaxPayloadLength} characters as JSON.");
    }
}

/// <summary>
/// Handles events. Returns how many nodes got the event.
/// </summary>
[Log]
public record SendWorkflowEventCommandHandler(IMilvaionRepositoryBase<WorkflowStepRun> StepRunRepository,
                                              IWorkflowEngineSignal EngineSignal = null,
                                              IDurableExecution Durable = null,
                                              IProjectContext ProjectContext = null) : IInterceptable, ICommandHandler<SendWorkflowEventCommand, int>
{
    /// <inheritdoc/>
    public async Task<Response<int>> Handle(SendWorkflowEventCommand request, CancellationToken cancellationToken)
    {
        var correlation = string.IsNullOrEmpty(request.Correlation) ? null : request.Correlation;

        // The repository keeps to the project of the request. Only nodes of runs that are still active: a node of a run
        // that ended waits for nothing.
        var waiting = await StepRunRepository.GetAllAsync(s => s.EventName == request.EventName && s.Status == WorkflowStepStatus.Running && (s.Correlation == null || s.Correlation == correlation)
                                                               && (s.Run.Status == WorkflowStatus.Pending || s.Run.Status == WorkflowStatus.Running),
                                                          projection: s => new WorkflowStepRun { Id = s.Id, RunId = s.RunId },
                                                          cancellationToken: cancellationToken);

        var ids = waiting.Select(s => s.Id).ToList();
        var payload = request.Payload?.ToJsonString() ?? "null";

        // Jobs whose durable code waits for the event (WaitForEventAsync). The event is also kept a short while for waits
        // that start just now.
        var durableReceived = Durable != null && ProjectContext?.Kind == ProjectScopeKind.Resolved
            ? await Durable.DeliverEventAsync(ProjectContext.ProjectId, request.EventName, correlation, payload, cancellationToken)
            : 0;

        if (ids.Count == 0)
            return durableReceived > 0
                ? Response<int>.Success(durableReceived, $"{durableReceived} suspended job(s) received the event.")
                : Response<int>.Success(0, "No step waits for this event.");

        var now = DateTime.UtcNow;

        var received = 0;

        // Conditional: a node that timed out in the meantime does not take the event. One row at a time, in the order of the
        // ids: an engine pass locks the step runs of its runs in that order, and a statement that held one of them while it
        // waited for another could deadlock with it.
        foreach (var id in ids.Order())
        {
            received += await StepRunRepository.ExecuteUpdateAsync(s => s.Id == id && s.Status == WorkflowStepStatus.Running && (s.Run.Status == WorkflowStatus.Pending || s.Run.Status == WorkflowStatus.Running),
                                                                   new SetPropertyBuilder<WorkflowStepRun>().SetPropertyValue(s => s.Status, WorkflowStepStatus.Completed)
                                                                                                            .SetPropertyValue(s => s.Port, "received")
                                                                                                            .SetPropertyValue(s => s.Output, payload)
                                                                                                            .SetPropertyValue(s => s.EndedAt, (DateTime?)now)
                                                                                                            .SetPropertyValue(s => s.WakeAt, (DateTime?)null)
                                                                                                            .SetPropertyValue(s => s.UpdatedAt, now),
                                                                   cancellationToken: cancellationToken);
        }

        if (received > 0 && EngineSignal != null)
            await EngineSignal.RunsChangedAsync([.. waiting.Select(s => s.RunId).Distinct()], cancellationToken);

        return Response<int>.Success(received + durableReceived, durableReceived > 0
            ? $"{received} step(s) and {durableReceived} suspended job(s) received the event."
            : $"{received} step(s) received the event.");
    }
}
