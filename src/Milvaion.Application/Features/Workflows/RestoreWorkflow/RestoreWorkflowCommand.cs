using FluentValidation;
using Milvaion.Application.Workflows;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Workflows.RestoreWorkflow;

/// <summary>
/// Copies the definition of an earlier version into the draft. It takes effect when it is published.
/// </summary>
public record RestoreWorkflowCommand : ICommand<bool>
{
    /// <summary>
    /// Workflow id.
    /// </summary>
    public Guid WorkflowId { get; set; }

    /// <summary>
    /// Version to restore.
    /// </summary>
    public int Version { get; set; }
}

/// <summary>
/// Throws the draft of a workflow away.
/// </summary>
public record DiscardWorkflowDraftCommand : ICommand<bool>
{
    /// <summary>
    /// Workflow id.
    /// </summary>
    public Guid WorkflowId { get; set; }
}

/// <summary>
/// Validator for <see cref="RestoreWorkflowCommand"/>.
/// </summary>
public sealed class RestoreWorkflowCommandValidator : AbstractValidator<RestoreWorkflowCommand>
{
    /// <inheritdoc cref="RestoreWorkflowCommandValidator"/>
    public RestoreWorkflowCommandValidator()
    {
        RuleFor(x => x.WorkflowId).NotEmpty();
        RuleFor(x => x.Version).GreaterThan(0);
    }
}

/// <summary>
/// Validator for <see cref="DiscardWorkflowDraftCommand"/>.
/// </summary>
public sealed class DiscardWorkflowDraftCommandValidator : AbstractValidator<DiscardWorkflowDraftCommand>
{
    /// <inheritdoc cref="DiscardWorkflowDraftCommandValidator"/>
    public DiscardWorkflowDraftCommandValidator() => RuleFor(x => x.WorkflowId).NotEmpty();
}

/// <summary>
/// Handles restoring. Settings such as the schedule are not part of the definition and stay.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.RestoreWorkflow)]
public record RestoreWorkflowCommandHandler(IMilvaionRepositoryBase<Workflow> WorkflowRepository) : IInterceptable, ICommandHandler<RestoreWorkflowCommand, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(RestoreWorkflowCommand request, CancellationToken cancellationToken)
    {
        var workflow = await WorkflowRepository.GetByIdAsync(request.WorkflowId, cancellationToken: cancellationToken);

        if (workflow == null)
            return Response<bool>.Error(false, "Workflow not found.");

        var version = WorkflowVersioning.Find(workflow, $"{request.Version}");

        if (version == null)
            return Response<bool>.Error(false, $"The workflow has no version {request.Version}.");

        var definition = WorkflowUpgrader.ToDefinition(version);

        WorkflowUpgrader.Upgrade(definition);

        workflow.DraftDefinition = definition;

        await WorkflowRepository.UpdateAsync(workflow, cancellationToken: cancellationToken);

        return Response<bool>.Success(true, $"Version {request.Version} is in the draft. Publish it to use it.");
    }
}

/// <summary>
/// Handles discarding the draft.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.DiscardWorkflowDraft)]
public record DiscardWorkflowDraftCommandHandler(IMilvaionRepositoryBase<Workflow> WorkflowRepository) : IInterceptable, ICommandHandler<DiscardWorkflowDraftCommand, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(DiscardWorkflowDraftCommand request, CancellationToken cancellationToken)
    {
        var workflow = await WorkflowRepository.GetByIdAsync(request.WorkflowId, cancellationToken: cancellationToken);

        if (workflow == null)
            return Response<bool>.Error(false, "Workflow not found.");

        workflow.DraftDefinition = null;

        await WorkflowRepository.UpdateAsync(workflow, cancellationToken: cancellationToken);

        return Response<bool>.Success(true);
    }
}
