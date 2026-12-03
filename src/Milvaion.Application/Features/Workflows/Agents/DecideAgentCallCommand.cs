using FluentValidation;
using Microsoft.AspNetCore.Http;
using Milvaion.Application.Features.Ai.Agents;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Application.Workflows;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.DataAccess.EfCore.Utils;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Workflows.Agents;

/// <summary>
/// Lets a tool call of an Agent node that waits for an approval run, or refuses it.
/// </summary>
public record DecideAgentCallCommand : ICommand<bool>
{
    /// <summary>The step run of the Agent node.</summary>
    public Guid StepRunId { get; set; }

    /// <summary>Index of the call's iteration.</summary>
    public int Index { get; set; }

    /// <summary>Whether the call may run.</summary>
    public bool Approve { get; set; }
}

/// <summary>
/// Validates <see cref="DecideAgentCallCommand"/>.
/// </summary>
public sealed class DecideAgentCallCommandValidator : AbstractValidator<DecideAgentCallCommand>
{
    /// <summary>
    /// Creates the rules.
    /// </summary>
    public DecideAgentCallCommandValidator()
    {
        RuleFor(x => x.StepRunId).NotEmpty();
        RuleFor(x => x.Index).GreaterThanOrEqualTo(0);
    }
}

/// <summary>
/// Handles <see cref="DecideAgentCallCommand"/>. A call is decided once; the agent goes on with it on its next turn.
/// </summary>
[Log]
public record DecideAgentCallCommandHandler(IMilvaionRepositoryBase<WorkflowStepRun> StepRunRepository,
                                            IMilvaionRepositoryBase<WorkflowAgentDecision> DecisionRepository,
                                            IHttpContextAccessor HttpContextAccessor,
                                            IWorkflowPayloadStore PayloadStore = null) : IInterceptable, ICommandHandler<DecideAgentCallCommand, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(DecideAgentCallCommand request, CancellationToken cancellationToken)
    {
        // The repositories keep to the project of the request.
        var head = await StepRunRepository.GetFirstOrDefaultAsync(s => s.Id == request.StepRunId && s.NodeType == WorkflowNodeType.Agent && s.Iteration == 0, cancellationToken: cancellationToken);

        if (head == null)
            return Response<bool>.Error(false, "There is no such agent.");

        if (head.Status != WorkflowStepStatus.Running)
            return Response<bool>.Error(false, "The agent does not wait any more.");

        var number = request.Index + 1;
        var row = await StepRunRepository.GetFirstOrDefaultAsync(s => s.RunId == head.RunId && s.StepId == head.StepId && s.Iteration == number, cancellationToken: cancellationToken);
        var output = row?.Output;

        if (row?.PayloadRef != null && PayloadStore != null)
            output = (await PayloadStore.LoadAsync([row.PayloadRef], cancellationToken)).GetValueOrDefault(row.PayloadRef);

        var call = WorkflowAgents.ReadIteration(output);

        if (call is not { Kind: AgentIterationKind.Tool, Status: AgentIterationStatus.AwaitingApproval })
            return Response<bool>.Error(false, "That call does not wait for a decision.");

        if (await DecisionRepository.GetFirstOrDefaultAsync(d => d.StepRunId == head.Id && d.Index == request.Index, cancellationToken: cancellationToken) != null)
            return Response<bool>.Error(false, "The call was decided already.");

        var now = DateTime.UtcNow;

        await DecisionRepository.AddAsync(new WorkflowAgentDecision
        {
            Id = Guid.CreateVersion7(),
            StepRunId = head.Id,
            Index = request.Index,
            ProjectId = head.ProjectId,
            Hash = call.Hash,
            Approve = request.Approve,
            DecidedBy = HttpContextAccessor.HttpContext?.User.Identity?.Name ?? "unknown",
            DecidedAt = now,
        }, cancellationToken: cancellationToken);

        // The agent goes on with it.
        await StepRunRepository.ExecuteUpdateAsync(s => s.Id == head.Id && s.Status == WorkflowStepStatus.Running,
                                                   new SetPropertyBuilder<WorkflowStepRun>().SetPropertyValue(s => s.WakeAt, (DateTime?)now),
                                                   cancellationToken: cancellationToken);

        return Response<bool>.Success(true, request.Approve ? "The call may run." : "The call was refused.");
    }
}
