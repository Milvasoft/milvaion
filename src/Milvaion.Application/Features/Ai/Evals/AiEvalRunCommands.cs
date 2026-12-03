using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Ai.Evals;

/// <summary>
/// Compares prompts and models on a dataset. The calls are made in the background.
/// </summary>
public record StartAiEvalRunCommand : ICommand<Guid>
{
    /// <summary>The most variants of a run.</summary>
    public const int MaxVariants = 6;

    /// <summary>Runs of a project that may wait or run at once.</summary>
    public const int MaxActiveRuns = 3;

    /// <summary>Calls of a run at most, the judges' included.</summary>
    public const int MaxCalls = 5_000;

    /// <summary>Place of the input in a prompt.</summary>
    public const string InputPlaceholder = "{{input}}";

    /// <summary>The dataset.</summary>
    public Guid DatasetId { get; set; }

    /// <summary>Name of the run.</summary>
    public string Name { get; set; }

    /// <summary>What is compared.</summary>
    public List<AiEvalVariant> Variants { get; set; } = [];
}

/// <summary>
/// Run validations.
/// </summary>
public sealed class StartAiEvalRunCommandValidator : AbstractValidator<StartAiEvalRunCommand>
{
    private const int _maxPromptLength = 50_000;

    ///<inheritdoc cref="StartAiEvalRunCommandValidator"/>
    public StartAiEvalRunCommandValidator()
    {
        RuleFor(r => r.DatasetId).NotEmpty().WithMessage("Dataset id is required.");
        RuleFor(r => r.Name).NotEmpty().WithMessage("Name is required.").MaximumLength(100).WithMessage("Name must be at most 100 characters.");
        RuleFor(r => r.Variants).NotEmpty().WithMessage("Add a variant.").Must(v => v == null || v.Count <= StartAiEvalRunCommand.MaxVariants).WithMessage($"A run may have at most {StartAiEvalRunCommand.MaxVariants} variants.");

        RuleForEach(r => r.Variants).Cascade(CascadeMode.Stop)
                                    .NotNull().WithMessage("A variant is empty.")
                                    .Must(v => !string.IsNullOrWhiteSpace(v.Name) && v.Name.Length <= 100).WithMessage("A variant needs a name of at most 100 characters.")
                                    .Must(v => v.ConnectionId != Guid.Empty).WithMessage("A variant needs an AI connection.")
                                    .Must(v => v.Prompt?.Contains(StartAiEvalRunCommand.InputPlaceholder, StringComparison.Ordinal) == true).WithMessage($"The prompt of a variant needs {StartAiEvalRunCommand.InputPlaceholder}.")
                                    .Must(v => v.Prompt.Length <= _maxPromptLength && (v.SystemPrompt?.Length ?? 0) <= _maxPromptLength && (v.Model?.Length ?? 0) <= 200).WithMessage($"Prompts may be at most {_maxPromptLength} characters.")
                                    .Must(v => v.MaxTokens is >= 1 and <= 128_000).WithMessage("The output tokens of a variant must be between 1 and 128000.")
                                    .Must(v => !AiEvalDatasetFieldsValidator<CreateAiEvalDatasetCommand>.HasNullCharacter(v.Name, v.Prompt, v.SystemPrompt, v.Model)).WithMessage("A variant contains a null character, which cannot be stored.");
    }
}

/// <summary>
/// Handles the start of a run.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.StartAiEvalRun)]
public record StartAiEvalRunCommandHandler(IMilvaionRepositoryBase<AiEvalDataset> DatasetRepository,
                                           IMilvaionRepositoryBase<AiEvalRun> RunRepository,
                                           IMilvaionDbContextAccessor DbContextAccessor,
                                           IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<StartAiEvalRunCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(StartAiEvalRunCommand request, CancellationToken cancellationToken)
    {
        var dataset = await DatasetRepository.GetByIdAsync(request.DatasetId, cancellationToken: cancellationToken);

        if (dataset is null)
            return Response<Guid>.Error(default, "Dataset not found.");

        if (!await DbContextAccessor.HasConnectionsAsync([.. request.Variants.Select(v => (Guid?)v.ConnectionId), .. dataset.Metrics.Select(m => m.ConnectionId)], cancellationToken))
            return Response<Guid>.Error(default, "AI connection not found.");

        var calls = dataset.Cases.Count * request.Variants.Count * (1 + dataset.Metrics.Count(m => m.Type == AiEvalMetricType.Judge));

        if (calls > StartAiEvalRunCommand.MaxCalls)
            return Response<Guid>.Error(default, $"The run would make {calls} calls; at most {StartAiEvalRunCommand.MaxCalls} are allowed. Use fewer cases, variants or judges.");

        // The runs of every project share the API instances.
        if (await DbContextAccessor.GetDbContext().Set<AiEvalRun>().CountAsync(r => r.Status == AiEvalRunStatus.Queued || r.Status == AiEvalRunStatus.Running, cancellationToken) >= StartAiEvalRunCommand.MaxActiveRuns)
            return Response<Guid>.Error(default, $"The project has {StartAiEvalRunCommand.MaxActiveRuns} runs that wait or run. Wait for one to end or cancel it.");

        var run = new AiEvalRun
        {
            Id = Guid.CreateVersion7(),
            ProjectId = dataset.ProjectId,
            DatasetId = dataset.Id,
            Name = request.Name.Trim(),
            Variants = request.Variants,
            Cases = dataset.Cases,
            Metrics = dataset.Metrics,
            Total = dataset.Cases.Count * request.Variants.Count,
            CreatedAt = DateTime.UtcNow,
            CreatedBy = HttpContextAccessor.HttpContext?.User?.Identity?.Name
        };

        await RunRepository.AddAsync(run, cancellationToken);

        return Response<Guid>.Success(run.Id);
    }
}

/// <summary>
/// Cancels a run. Answers it has stay.
/// </summary>
public record CancelAiEvalRunCommand : ICommand<Guid>
{
    /// <summary>Id of the run.</summary>
    public Guid RunId { get; set; }
}

/// <summary>
/// Handles the cancellation.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.CancelAiEvalRun)]
public record CancelAiEvalRunCommandHandler(IMilvaionDbContextAccessor DbContextAccessor) : IInterceptable, ICommandHandler<CancelAiEvalRunCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(CancelAiEvalRunCommand request, CancellationToken cancellationToken)
    {
        var changed = await DbContextAccessor.GetDbContext().Set<AiEvalRun>()
                                             .Where(r => r.Id == request.RunId && (r.Status == AiEvalRunStatus.Queued || r.Status == AiEvalRunStatus.Running))
                                             .ExecuteUpdateAsync(s => s.SetProperty(r => r.Status, AiEvalRunStatus.Cancelled).SetProperty(r => r.FinishedAt, DateTime.UtcNow), cancellationToken);

        return changed == 0 ? Response<Guid>.Error(request.RunId, "There is no such run, or it has ended.") : Response<Guid>.Success(request.RunId);
    }
}

/// <summary>
/// Deletes a run with its answers. Recorded usage stays.
/// </summary>
public record DeleteAiEvalRunCommand : ICommand<Guid>
{
    /// <summary>Id of the run.</summary>
    public Guid RunId { get; set; }
}

/// <summary>
/// Handles run deletion.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.DeleteAiEvalRun)]
public record DeleteAiEvalRunCommandHandler(IMilvaionDbContextAccessor DbContextAccessor) : IInterceptable, ICommandHandler<DeleteAiEvalRunCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteAiEvalRunCommand request, CancellationToken cancellationToken)
        => await DbContextAccessor.GetDbContext().Set<AiEvalRun>().Where(r => r.Id == request.RunId).ExecuteDeleteAsync(cancellationToken) == 0
            ? Response<Guid>.Error(request.RunId, "Run not found.")
            : Response<Guid>.Success(request.RunId);
}
