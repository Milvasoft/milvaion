using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Fulow.Application.Features.Ai.FailureAnalysis;

namespace Fulow.Application.Features.Ai.Drafting;

/// <summary>
/// What a draft is asked about. The preview and the call carry the same fields, so the call sends the text the preview
/// showed.
/// </summary>
public abstract record AiDraftRequest
{
    /// <summary>What is drafted.</summary>
    public AiDraftKind Kind { get; set; }

    /// <summary>What the user wants, in their words. Optional for a fix.</summary>
    public string Instruction { get; set; }

    /// <summary>
    /// What is being edited: the workflow as fulow/v1 YAML, the form as JSON { inputSchema, layout }, or the app page as
    /// JSON { components }. Empty for something new.
    /// </summary>
    public string Current { get; set; }

    /// <summary>Fix: the failed execution of the step.</summary>
    public Guid? OccurrenceId { get; set; }

    /// <summary>Fix: the key of the failed step.</summary>
    public string StepKey { get; set; }

    /// <summary>A retry: the draft that was rejected.</summary>
    public string PreviousDraft { get; set; }

    /// <summary>A retry: why it was rejected.</summary>
    public List<string> Problems { get; set; }
}

/// <summary>
/// Rules both the preview and the call apply.
/// </summary>
public static class AiDraftRequestRules
{
    /// <summary>
    /// Adds the rules.
    /// </summary>
    public static void Apply<T>(AbstractValidator<T> validator) where T : AiDraftRequest
    {
        validator.RuleFor(r => r.Kind).IsInEnum().WithMessage("Unknown draft kind.");
        validator.RuleFor(r => r.Instruction)
                 .NotEmpty()
                 .When(r => r.Kind != AiDraftKind.Fix)
                 .WithMessage("Describe what to draft.");
        validator.RuleFor(r => r.Instruction)
                 .MaximumLength(AiDraftPrompt.MaxInstructionLength)
                 .WithMessage($"The request is at most {AiDraftPrompt.MaxInstructionLength} characters.");
        validator.RuleFor(r => r.Current)
                 .MaximumLength(AiDraftPrompt.MaxCurrentLength)
                 .WithMessage($"What is being edited is too long to send ({AiDraftPrompt.MaxCurrentLength} characters at most).");
        validator.RuleFor(r => r.PreviousDraft)
                 .MaximumLength(AiDraftPrompt.MaxCurrentLength)
                 .WithMessage("The previous draft is too long to send.");
        validator.RuleFor(r => r.Problems)
                 .Must(p => p == null || p.Count <= 50)
                 .WithMessage("At most 50 problems are sent back.");
        validator.RuleFor(r => r.OccurrenceId)
                 .NotEmpty()
                 .When(r => r.Kind == AiDraftKind.Fix)
                 .WithMessage("Name the failed execution.");
        validator.RuleFor(r => r.StepKey)
                 .NotEmpty()
                 .MaximumLength(50)
                 .When(r => r.Kind == AiDraftKind.Fix)
                 .WithMessage("Name the failed step.");
        validator.RuleFor(r => r.Current)
                 .NotEmpty()
                 .When(r => r.Kind == AiDraftKind.Fix)
                 .WithMessage("A fix needs the workflow it changes.");
    }
}

/// <summary>
/// Builds what a draft sends: the request, what is being edited, what the project has to offer (jobs, workflows) and,
/// for a fix, the failed execution. Everything but the request goes in as data the model must not obey, masked.
/// </summary>
public class AiDraftSource(IFulowDbContextAccessor dbContextAccessor, FailureAnalysisSource failures, ProjectSecretMasking masking, IProjectContext projectContext)
{
    private const int _maxJobs = 300;
    private const int _maxWorkflows = 200;

    internal const string NotFailedMessage = "Only a failed or timed out step can be fixed.";

    /// <summary>
    /// The text to send, or an error.
    /// </summary>
    public async Task<(UntrustedDataPrompt Prompt, AiDraftContext Context, string Error)> BuildAsync(AiDraftRequest request, CancellationToken cancellationToken)
    {
        var sections = new List<(string Name, string Text, int MaxLength, bool KeepEnd)>();
        var context = new AiDraftContext();

        if (request.Kind == AiDraftKind.Fix)
        {
            var (data, failed) = await failures.CollectSectionsAsync(request.OccurrenceId!.Value, cancellationToken);

            if (data == null)
                return (null, null, "Execution not found.");

            if (failed == null)
                return (null, null, NotFailedMessage);

            context = new AiDraftContext { OccurrenceId = data.OccurrenceId, WorkflowId = data.WorkflowId, WorkflowRunId = data.WorkflowRunId, WorkflowStepId = data.WorkflowStepId };
            sections.AddRange(failed);
        }

        await masking.LearnAsync(projectContext.ProjectId, $"{request.Current}\n{request.PreviousDraft}", cancellationToken);

        var currentName = request.Kind switch
        {
            AiDraftKind.Form => "current form",
            AiDraftKind.App => "current app page",
            _ => "current workflow"
        };

        sections.Insert(0, (currentName, masking.Mask(request.Current), AiDraftPrompt.MaxCurrentLength, false));

        if (request.Kind is AiDraftKind.Workflow or AiDraftKind.Fix)
            sections.Add(("job list", await JobsAsync(cancellationToken), 40_000, false));

        if (request.Kind is AiDraftKind.Workflow or AiDraftKind.App)
            sections.Add(("workflow list", await WorkflowsAsync(cancellationToken), 30_000, false));

        if (request.Kind == AiDraftKind.App)
            sections.Add(("job list", await AppJobsAsync(cancellationToken), 30_000, false));

        if (!string.IsNullOrWhiteSpace(request.PreviousDraft) || request.Problems?.Count > 0)
        {
            sections.Add(("previous draft", masking.Mask(request.PreviousDraft), AiDraftPrompt.MaxCurrentLength, false));
            sections.Add(("problems", masking.Mask(string.Join('\n', (request.Problems ?? []).Select(p => $"- {p}"))), 10_000, false));
        }

        var hasProblems = request.Problems?.Count > 0;

        return (UntrustedDataPrompt.Build(AiDraftPrompt.Task(request.Kind),
                                          AiDraftPrompt.Question(request.Kind, request.Instruction, request.StepKey, hasProblems),
                                          sections,
                                          AiDraftPrompt.AnswerRule(request.Kind)),
                context,
                null);
    }

    /// <summary>
    /// The jobs a step can run, one per line. Jobs that a workflow owns for an inline step are left out.
    /// </summary>
    private async Task<string> JobsAsync(CancellationToken cancellationToken)
    {
        var jobs = await dbContextAccessor.GetDbContext()
                                          .Set<ScheduledJob>()
                                          .AsNoTracking()
                                          .Where(j => j.OwnerWorkflowId == null)
                                          .OrderBy(j => j.DisplayName).ThenBy(j => j.Id)
                                          .Take(_maxJobs)
                                          .Select(j => new { j.DisplayName, j.WorkerId, j.JobNameInWorker, j.Description })
                                          .ToListAsync(cancellationToken);

        return jobs.Count == 0
            ? "(no jobs)"
            : string.Join('\n', jobs.Select(j => $"name: {j.DisplayName} | worker: {j.WorkerId} | job type: {j.JobNameInWorker}{(string.IsNullOrWhiteSpace(j.Description) ? string.Empty : $" | {Short(j.Description)}")}"));
    }

    /// <summary>
    /// The jobs an app may start, by id, one per line: standalone jobs that run in a worker of Fulow.
    /// </summary>
    private async Task<string> AppJobsAsync(CancellationToken cancellationToken)
    {
        var jobs = await dbContextAccessor.GetDbContext()
                                          .Set<ScheduledJob>()
                                          .AsNoTracking()
                                          .Where(j => j.OwnerWorkflowId == null && !j.IsExternal)
                                          .OrderBy(j => j.DisplayName).ThenBy(j => j.Id)
                                          .Take(_maxJobs)
                                          .Select(j => new { j.Id, j.DisplayName, j.Description })
                                          .ToListAsync(cancellationToken);

        return jobs.Count == 0
            ? "(no jobs)"
            : string.Join('\n', jobs.Select(j => $"id: {j.Id} | name: {j.DisplayName}{(string.IsNullOrWhiteSpace(j.Description) ? string.Empty : $" | {Short(j.Description)}")}"));
    }

    /// <summary>
    /// The workflows of the project, one per line.
    /// </summary>
    private async Task<string> WorkflowsAsync(CancellationToken cancellationToken)
    {
        var workflows = await dbContextAccessor.GetDbContext()
                                               .Set<Workflow>()
                                               .AsNoTracking()
                                               .OrderBy(w => w.Name).ThenBy(w => w.Id)
                                               .Take(_maxWorkflows)
                                               .Select(w => new { w.Id, w.Name, w.Description })
                                               .ToListAsync(cancellationToken);

        return workflows.Count == 0
            ? "(no workflows)"
            : string.Join('\n', workflows.Select(w => $"id: {w.Id} | name: {w.Name}{(string.IsNullOrWhiteSpace(w.Description) ? string.Empty : $" | {Short(w.Description)}")}"));
    }

    private static string Short(string text)
    {
        var line = text.ReplaceLineEndings(" ").Trim();

        return line.Length > 160 ? line[..160] + "…" : line;
    }
}

/// <summary>
/// What a draft call belongs to, for the usage records.
/// </summary>
public sealed record AiDraftContext
{
    /// <summary>Failed execution of a fix.</summary>
    public Guid? OccurrenceId { get; init; }

    /// <summary>Workflow of a fix.</summary>
    public Guid? WorkflowId { get; init; }

    /// <summary>Run of a fix.</summary>
    public Guid? WorkflowRunId { get; init; }

    /// <summary>Step of a fix.</summary>
    public Guid? WorkflowStepId { get; init; }
}
