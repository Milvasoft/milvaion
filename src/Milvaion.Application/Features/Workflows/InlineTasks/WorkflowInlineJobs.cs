using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Workflows;
using Milvasoft.Milvaion.Sdk.Models;

namespace Milvaion.Application.Features.Workflows.InlineTasks;

/// <summary>
/// The jobs behind the inline steps of a workflow: created, kept up to date and deleted with the workflow.
/// </summary>
public static class WorkflowInlineJobs
{
    /// <summary>
    /// Tag of the jobs behind inline steps.
    /// </summary>
    public const string Tag = "workflow-inline";

    /// <summary>
    /// Makes the jobs behind the inline steps of a definition and points the steps at them. A missing job is created; for
    /// a published definition the jobs take the worker, job type and data of their steps. The routing pattern of a step is
    /// filled in from its worker.
    /// </summary>
    /// <param name="workflow">The workflow (its id, project and name).</param>
    /// <param name="definition">The definition that is saved. Its steps are changed.</param>
    /// <param name="published">Whether the definition is the one runs use.</param>
    /// <param name="jobRepository">Jobs.</param>
    /// <param name="workerStore">Workers.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>Why it cannot be saved; null when it can.</returns>
    public static async Task<string> SyncAsync(Workflow workflow,
                                               WorkflowDefinition definition,
                                               bool published,
                                               IMilvaionRepositoryBase<ScheduledJob> jobRepository,
                                               IWorkerStore workerStore,
                                               CancellationToken cancellationToken)
    {
        var steps = (definition?.Steps ?? []).Where(WorkflowInlineTasks.IsInline).ToList();

        if (steps.Count == 0)
            return null;

        var workflowId = workflow.Id;
        var owned = await jobRepository.GetAllAsync(condition: j => j.OwnerWorkflowId == workflowId, projection: j => j, cancellationToken: cancellationToken);
        var byStep = owned.Where(j => j.OwnerStepId.HasValue).GroupBy(j => j.OwnerStepId.Value).ToDictionary(g => g.Key, g => g.First());
        var workers = new Dictionary<string, CachedWorker>(StringComparer.Ordinal);
        var now = DateTime.UtcNow;

        foreach (var step in steps)
        {
            WorkflowInlineTask task;

            try
            {
                task = WorkflowInlineTasks.Read(step.Config);
            }
            catch (FormatException ex)
            {
                return $"Step '{step.StepName}', {ex.Message}";
            }

            byStep.TryGetValue(step.Id, out var job);

            if (!workers.TryGetValue(task.WorkerId, out var worker))
            {
                worker = workerStore == null ? null : await workerStore.GetWorkerAsync(task.WorkerId, cancellationToken);
                workers[task.WorkerId] = worker;
            }

            var known = job != null && job.WorkerId == task.WorkerId && job.JobNameInWorker == task.JobType;

            if (worker == null && !known && task.RoutingPattern == null && published)
                return $"Step '{step.StepName}', Config.inline.workerId: Worker '{task.WorkerId}' is not known. Start it once so that its job types are known.";

            if (worker?.JobNames is { Count: > 0 } jobNames && !jobNames.Contains(task.JobType))
                return $"Step '{step.StepName}', Config.inline.jobType: Worker '{task.WorkerId}' has no job type '{task.JobType}'.";

            var routingPattern = worker?.RoutingPatterns?.GetValueOrDefault(task.JobType) ?? task.RoutingPattern ?? (known ? job.RoutingPattern : null);

            step.Config = WorkflowInlineTasks.Write(step.Config, task with { RoutingPattern = routingPattern });

            var data = WorkflowInlineTasks.FixedData(step.Input);
            var name = DisplayName(workflow, step);

            if (job == null)
            {
                job = new ScheduledJob
                {
                    Id = Guid.CreateVersion7(),
                    ProjectId = workflow.ProjectId,
                    DisplayName = name,
                    Description = $"Inline step '{step.StepName}' of workflow '{workflow.Name}'. Change it in the workflow.",
                    Tags = Tag,
                    WorkerId = task.WorkerId,
                    JobNameInWorker = task.JobType,
                    RoutingPattern = routingPattern,
                    JobData = data,
                    // Never on the schedule: it runs only as the step.
                    IsActive = false,
                    ExecuteAt = now,
                    OwnerWorkflowId = workflow.Id,
                    OwnerStepId = step.Id,
                };

                await jobRepository.AddAsync(job, cancellationToken);

                byStep[step.Id] = job;
            }
            else if (published && (job.WorkerId != task.WorkerId || job.JobNameInWorker != task.JobType || job.RoutingPattern != routingPattern || job.JobData != data || job.DisplayName != name))
            {
                var definitionChanged = job.WorkerId != task.WorkerId || job.JobNameInWorker != task.JobType || job.JobData != data;

                job.DisplayName = name;
                job.WorkerId = task.WorkerId;
                job.JobNameInWorker = task.JobType;
                job.RoutingPattern = routingPattern;
                job.JobData = data;

                if (definitionChanged)
                    job.Version++;

                await jobRepository.UpdateAsync(job, cancellationToken);
            }

            step.JobId = job.Id;
        }

        return null;
    }

    /// <summary>
    /// Deletes the jobs of the workflow that no step refers to: not the published definition, the draft or any version.
    /// Such a job never ran, since only a published step runs.
    /// </summary>
    public static async Task DeleteUnusedAsync(Workflow workflow, IMilvaionRepositoryBase<ScheduledJob> jobRepository, CancellationToken cancellationToken)
    {
        var used = UsedJobIds(workflow);
        var workflowId = workflow.Id;
        var owned = await jobRepository.GetAllAsync(condition: j => j.OwnerWorkflowId == workflowId, projection: ScheduledJob.Projections.OnlyId, cancellationToken: cancellationToken);
        var unused = owned.Select(j => j.Id).Where(id => !used.Contains(id)).ToList();

        if (unused.Count > 0)
            await jobRepository.ExecuteDeleteAsync(j => unused.Contains(j.Id) && j.OwnerWorkflowId == workflowId, cancellationToken: cancellationToken);
    }

    /// <summary>
    /// The jobs the steps of a workflow refer to, in the published definition, the draft and every version.
    /// </summary>
    public static HashSet<Guid> UsedJobIds(Workflow workflow)
    {
        var ids = (workflow.Definition?.Steps ?? []).Concat(workflow.DraftDefinition?.Steps ?? []).Where(s => s.JobId.HasValue).Select(s => s.JobId.Value).ToHashSet();

        foreach (var version in workflow.Versions ?? [])
            ids.UnionWith((version.Steps ?? []).Where(s => s.JobId.HasValue).Select(s => s.JobId.Value));

        return ids;
    }

    /// <summary>
    /// Name of the job behind an inline step.
    /// </summary>
    public static string DisplayName(Workflow workflow, WorkflowStepDefinition step)
    {
        var name = $"{workflow.Name} / {(string.IsNullOrWhiteSpace(step.StepName) ? step.Key : step.StepName)}";

        return name.Length > 200 ? name[..200] : name;
    }
}
