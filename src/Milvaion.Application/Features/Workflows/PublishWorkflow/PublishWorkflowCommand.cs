using FluentValidation;
using Milvaion.Application.Features.Workflows.InlineTasks;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Workflows;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Ef.Transaction;
using Milvasoft.Interception.Interceptors.Logging;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows.PublishWorkflow;

/// <summary>
/// Makes the draft of a workflow the version new runs use.
/// </summary>
public record PublishWorkflowCommand : ICommand<int>
{
    /// <summary>
    /// Workflow id.
    /// </summary>
    public Guid WorkflowId { get; set; }
}

/// <summary>
/// Validator for <see cref="PublishWorkflowCommand"/>.
/// </summary>
public sealed class PublishWorkflowCommandValidator : AbstractValidator<PublishWorkflowCommand>
{
    /// <inheritdoc cref="PublishWorkflowCommandValidator"/>
    public PublishWorkflowCommandValidator() => RuleFor(x => x.WorkflowId).NotEmpty();
}

/// <summary>
/// Handles publishing. Returns the version that is published now.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.PublishWorkflow)]
[Transaction]
public record PublishWorkflowCommandHandler(IMilvaionRepositoryBase<Workflow> WorkflowRepository, IMilvaionRepositoryBase<ScheduledJob> JobRepository, IWorkerStore WorkerStore) : IInterceptable, ICommandHandler<PublishWorkflowCommand, int>
{
    /// <inheritdoc/>
    public async Task<Response<int>> Handle(PublishWorkflowCommand request, CancellationToken cancellationToken)
    {
        var workflow = await WorkflowRepository.GetByIdAsync(request.WorkflowId, cancellationToken: cancellationToken);

        if (workflow == null)
            return Response<int>.Error(default, "Workflow not found.");

        if (workflow.DraftDefinition == null)
            return Response<int>.Error(default, "The workflow has no draft to publish.");

        WorkflowUpgrader.Upgrade(workflow.Definition);

        // The jobs behind inline steps take what the steps run now.
        var inlineError = await WorkflowInlineJobs.SyncAsync(workflow, workflow.DraftDefinition, true, JobRepository, WorkerStore, cancellationToken);

        if (inlineError != null)
            return Response<int>.Error(default, inlineError);

        var jobIds = WorkflowInlineBody.Flatten((workflow.Definition?.Steps ?? []).Concat(workflow.DraftDefinition.Steps)).Where(s => s.JobId.HasValue).Select(s => s.JobId.Value).Distinct().ToList();
        var jobs = (await JobRepository.GetAllAsync(j => jobIds.Contains(j.Id),
                                                    projection: j => new ScheduledJob { Id = j.Id, DisplayName = j.DisplayName, Version = j.Version },
                                                    cancellationToken: cancellationToken)).ToList();

        var errors = WorkflowVersioning.Validate(workflow.DraftDefinition, jobs.Select(j => j.Id));

        if (errors.Count == 0 && workflow.CronExpression != null)
            errors.AddRange(WorkflowInputSchema.Validate(workflow.DraftDefinition.InputSchema, workflow.ScheduleInput == null ? null : JsonNode.Parse(workflow.ScheduleInput)).Select(e => $"ScheduleInput: {e}"));

        if (errors.Count > 0)
            return Response<int>.Error(default, string.Join(' ', errors));

        // A draft that differs only in its layout is published as well, without a new version.
        var previous = WorkflowVersioning.CreateSnapshot(workflow);
        var changed = !WorkflowDefinitionBuilder.AreEqual(workflow.Definition, workflow.DraftDefinition);

        workflow.Definition = workflow.DraftDefinition;

        if (changed)
            WorkflowVersioning.AddVersion(workflow, previous, jobs);

        workflow.DraftDefinition = null;

        await WorkflowRepository.UpdateAsync(workflow, cancellationToken: cancellationToken);

        await WorkflowInlineJobs.DeleteUnusedAsync(workflow, JobRepository, cancellationToken);

        return Response<int>.Success(workflow.Version, $"Version {workflow.Version} is published.");
    }
}
