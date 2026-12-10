using FluentValidation;
using Milvaion.Application.Importing;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Workflows;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Ef.Transaction;
using Milvasoft.Interception.Interceptors.Logging;
using System.Text.Json.Nodes;

namespace Milvaion.Application.Features.Workflows.InlineTasks;

/// <summary>
/// Makes the job behind an inline step a job of its own, and points the step at it as an "existing job" step. Runs do
/// the same as before: the fixed part of the step's data moves into the job, the expressions stay in the step.
/// </summary>
public record PromoteWorkflowStepCommand : ICommand<Guid>
{
    /// <summary>
    /// Workflow id.
    /// </summary>
    public Guid WorkflowId { get; set; }

    /// <summary>
    /// Id of the inline step.
    /// </summary>
    public Guid StepId { get; set; }

    /// <summary>
    /// Name of the new job. The step's name when empty.
    /// </summary>
    public string JobName { get; set; }
}

/// <summary>
/// Validator for <see cref="PromoteWorkflowStepCommand"/>.
/// </summary>
public sealed class PromoteWorkflowStepCommandValidator : AbstractValidator<PromoteWorkflowStepCommand>
{
    /// <inheritdoc cref="PromoteWorkflowStepCommandValidator"/>
    public PromoteWorkflowStepCommandValidator()
    {
        RuleFor(x => x.WorkflowId).NotEmpty();
        RuleFor(x => x.StepId).NotEmpty();
        RuleFor(x => x.JobName).MaximumLength(200);
    }
}

/// <summary>
/// Handles promoting. The draft changes when there is one; otherwise the published definition, as a new version.
/// </summary>
[Log]
[Transaction]
public record PromoteWorkflowStepCommandHandler(IMilvaionRepositoryBase<Workflow> WorkflowRepository,
                                                IMilvaionRepositoryBase<ScheduledJob> JobRepository,
                                                IWorkerStore WorkerStore) : IInterceptable, ICommandHandler<PromoteWorkflowStepCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(PromoteWorkflowStepCommand request, CancellationToken cancellationToken)
    {
        var workflow = await WorkflowRepository.GetByIdAsync(request.WorkflowId, cancellationToken: cancellationToken);

        if (workflow == null)
            return Response<Guid>.Error(default, "Workflow not found.");

        WorkflowUpgrader.Upgrade(workflow.Definition);

        var published = workflow.Definition?.Steps.Find(s => s.Id == request.StepId && WorkflowInlineTasks.IsInline(s));
        var draft = workflow.DraftDefinition?.Steps.Find(s => s.Id == request.StepId && WorkflowInlineTasks.IsInline(s));
        var source = draft ?? published;

        if (source == null)
            return Response<Guid>.Error(default, "The workflow has no inline step with this id.");

        // The job is made when the step is saved; a step saved before inline jobs existed gets it now.
        var definitionOfSource = draft != null ? workflow.DraftDefinition : workflow.Definition;
        var syncError = await WorkflowInlineJobs.SyncAsync(workflow, definitionOfSource, draft == null, JobRepository, WorkerStore, cancellationToken);

        if (syncError != null)
            return Response<Guid>.Error(default, syncError);

        var task = WorkflowInlineTasks.Read(source.Config);
        var jobId = source.JobId!.Value;
        var job = await JobRepository.GetByIdAsync(jobId, cancellationToken: cancellationToken);

        if (job == null || job.OwnerWorkflowId != workflow.Id)
            return Response<Guid>.Error(default, "The job of the step was not found.");

        var (fixedData, expressions) = ImportWorkflows.SplitExpressions(source.Input);

        job.OwnerWorkflowId = null;
        job.OwnerStepId = null;
        job.DisplayName = string.IsNullOrWhiteSpace(request.JobName) ? (string.IsNullOrWhiteSpace(source.StepName) ? job.DisplayName : source.StepName.Trim()) : request.JobName.Trim();
        job.Description = $"Promoted from step '{source.StepName}' of workflow '{workflow.Name}'.";
        job.Tags = null;
        job.WorkerId = task.WorkerId;
        job.JobNameInWorker = task.JobType;
        job.RoutingPattern = task.RoutingPattern ?? job.RoutingPattern;
        job.JobData = fixedData?.ToJsonString() ?? "{}";
        job.Version++;

        await JobRepository.UpdateAsync(job, cancellationToken);

        var snapshot = WorkflowVersioning.CreateSnapshot(workflow);
        var previousJobs = await LoadJobsAsync(workflow.Definition, cancellationToken);

        // With a draft, the draft changes and takes effect when it is published: the published step may run other data,
        // and keeps doing so as an inline step (it runs what its version holds, whoever owns the job).
        if (draft != null)
        {
            Detach(draft, jobId, expressions);
        }
        else
        {
            Detach(published, jobId, expressions);

            // It does the same, but reads differently: a new version, so the history shows it.
            WorkflowVersioning.AddVersion(workflow, snapshot, previousJobs);
        }

        await WorkflowRepository.UpdateAsync(workflow, cancellationToken: cancellationToken);

        return Response<Guid>.Success(jobId, "The step now runs a job of its own.");
    }

    private static void Detach(WorkflowStepDefinition step, Guid jobId, JsonObject expressions)
    {
        step.Config = WorkflowInlineTasks.Remove(step.Config);
        step.JobId = jobId;
        step.Input = expressions;
    }

    private async Task<List<ScheduledJob>> LoadJobsAsync(WorkflowDefinition definition, CancellationToken cancellationToken)
    {
        var ids = (definition?.Steps ?? []).Where(s => s.JobId.HasValue).Select(s => s.JobId.Value).Distinct().ToList();

        if (ids.Count == 0)
            return [];

        return [.. await JobRepository.GetAllAsync(j => ids.Contains(j.Id), projection: j => new ScheduledJob { Id = j.Id, DisplayName = j.DisplayName, Version = j.Version }, cancellationToken: cancellationToken)];
    }
}
