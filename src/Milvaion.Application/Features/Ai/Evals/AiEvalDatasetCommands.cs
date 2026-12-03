using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Ai.Evals;

/// <summary>
/// The fields of a dataset.
/// </summary>
public abstract record AiEvalDatasetFields
{
    /// <summary>The most cases of a dataset.</summary>
    public const int MaxCases = 200;

    /// <summary>The most metrics of a dataset.</summary>
    public const int MaxMetrics = 10;

    /// <summary>The longest text of a case.</summary>
    public const int MaxTextLength = 20_000;

    /// <summary>The most characters of all cases and metrics together.</summary>
    public const int MaxTotalLength = 1_000_000;

    /// <summary>Name.</summary>
    public string Name { get; set; }

    /// <summary>What it is for.</summary>
    public string Description { get; set; }

    /// <summary>The cases.</summary>
    public List<AiEvalCase> Cases { get; set; } = [];

    /// <summary>The metrics.</summary>
    public List<AiEvalMetric> Metrics { get; set; } = [];

    /// <summary>
    /// Writes the fields to <paramref name="dataset"/>.
    /// </summary>
    public void ApplyTo(AiEvalDataset dataset)
    {
        dataset.Name = Name.Trim();
        dataset.Description = Description?.Trim();
        dataset.Cases = Cases;
        dataset.Metrics = Metrics;
        dataset.CaseCount = Cases.Count;
        dataset.MetricCount = Metrics.Count;
    }
}

/// <summary>
/// Validations shared by create and update.
/// </summary>
public abstract class AiEvalDatasetFieldsValidator<T> : AbstractValidator<T> where T : AiEvalDatasetFields
{
    ///<inheritdoc cref="AiEvalDatasetFieldsValidator{T}"/>
    protected AiEvalDatasetFieldsValidator()
    {
        RuleFor(d => d.Name).NotEmpty().WithMessage("Name is required.").MaximumLength(100).WithMessage("Name must be at most 100 characters.");
        RuleFor(d => d.Description).MaximumLength(500).WithMessage("Description must be at most 500 characters.");
        RuleFor(d => d.Cases).NotEmpty().WithMessage("Add a case.").Must(c => c == null || c.Count <= AiEvalDatasetFields.MaxCases).WithMessage($"A dataset may have at most {AiEvalDatasetFields.MaxCases} cases.");
        RuleFor(d => d.Metrics).NotEmpty().WithMessage("Add a metric.").Must(m => m == null || m.Count <= AiEvalDatasetFields.MaxMetrics).WithMessage($"A dataset may have at most {AiEvalDatasetFields.MaxMetrics} metrics.");

        RuleFor(d => d).Must(d => (d.Cases ?? []).Sum(c => (c?.Input?.Length ?? 0) + (c?.Expected?.Length ?? 0) + (c?.Name?.Length ?? 0)) + (d.Metrics ?? []).Sum(m => m?.Value?.Length ?? 0) <= AiEvalDatasetFields.MaxTotalLength)
                       .WithMessage($"Cases and metrics may have at most {AiEvalDatasetFields.MaxTotalLength} characters together.");

        RuleForEach(d => d.Cases).Cascade(CascadeMode.Stop)
                                 .Must(c => !string.IsNullOrWhiteSpace(c?.Input)).WithMessage("A case needs an input.")
                                 .Must(c => c.Input.Length <= AiEvalDatasetFields.MaxTextLength && (c.Expected?.Length ?? 0) <= AiEvalDatasetFields.MaxTextLength && (c.Name?.Length ?? 0) <= 100).WithMessage($"Texts of a case may be at most {AiEvalDatasetFields.MaxTextLength} characters, its name 100.")
                                 .Must(c => !HasNullCharacter(c.Name, c.Input, c.Expected)).WithMessage("A case contains a null character, which cannot be stored.");

        RuleForEach(d => d.Metrics).Cascade(CascadeMode.Stop).NotNull().WithMessage("A metric is empty.").Custom((metric, context) =>
        {
            if (metric.Value?.Length > AiEvalDatasetFields.MaxTextLength)
                context.AddFailure($"The value of a metric may be at most {AiEvalDatasetFields.MaxTextLength} characters.");

            foreach (var error in AiEvalMetrics.Check(metric))
                context.AddFailure(error);

            if (HasNullCharacter(metric.Value, metric.Model))
                context.AddFailure("A metric contains a null character, which cannot be stored.");
        });
    }

    internal static bool HasNullCharacter(params string[] texts) => texts.Any(t => t?.Contains('\0') == true);
}

/// <summary>
/// Creates a dataset in the current project.
/// </summary>
public record CreateAiEvalDatasetCommand : AiEvalDatasetFields, ICommand<Guid>;

/// <summary>
/// Dataset creation validations.
/// </summary>
public sealed class CreateAiEvalDatasetCommandValidator : AiEvalDatasetFieldsValidator<CreateAiEvalDatasetCommand>;

/// <summary>
/// Handles dataset creation.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.CreateAiEvalDataset)]
public record CreateAiEvalDatasetCommandHandler(IMilvaionRepositoryBase<AiEvalDataset> DatasetRepository,
                                                IMilvaionDbContextAccessor DbContextAccessor,
                                                IProjectContext ProjectContext) : IInterceptable, ICommandHandler<CreateAiEvalDatasetCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(CreateAiEvalDatasetCommand request, CancellationToken cancellationToken)
    {
        if (ProjectContext?.Kind != ProjectScopeKind.Resolved)
            return Response<Guid>.Error(default, "Select a project before creating a dataset.");

        if (!await DbContextAccessor.HasConnectionsAsync(request.Metrics.Select(m => m.ConnectionId), cancellationToken))
            return Response<Guid>.Error(default, "AI connection not found.");

        var dataset = new AiEvalDataset { Id = Guid.CreateVersion7(), ProjectId = ProjectContext.ProjectId };

        request.ApplyTo(dataset);

        await DatasetRepository.AddAsync(dataset, cancellationToken);

        return Response<Guid>.Success(dataset.Id);
    }
}

/// <summary>
/// Replaces a dataset. Runs keep the cases and metrics they were started with.
/// </summary>
public record UpdateAiEvalDatasetCommand : AiEvalDatasetFields, ICommand<Guid>
{
    /// <summary>Id of the dataset.</summary>
    public Guid Id { get; set; }
}

/// <summary>
/// Dataset update validations.
/// </summary>
public sealed class UpdateAiEvalDatasetCommandValidator : AiEvalDatasetFieldsValidator<UpdateAiEvalDatasetCommand>
{
    ///<inheritdoc cref="UpdateAiEvalDatasetCommandValidator"/>
    public UpdateAiEvalDatasetCommandValidator() => RuleFor(d => d.Id).NotEmpty().WithMessage("Dataset id is required.");
}

/// <summary>
/// Handles dataset updates.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.UpdateAiEvalDataset)]
public record UpdateAiEvalDatasetCommandHandler(IMilvaionRepositoryBase<AiEvalDataset> DatasetRepository,
                                                IMilvaionDbContextAccessor DbContextAccessor) : IInterceptable, ICommandHandler<UpdateAiEvalDatasetCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(UpdateAiEvalDatasetCommand request, CancellationToken cancellationToken)
    {
        var dataset = await DatasetRepository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (dataset is null)
            return Response<Guid>.Error(request.Id, "Dataset not found.");

        if (!await DbContextAccessor.HasConnectionsAsync(request.Metrics.Select(m => m.ConnectionId), cancellationToken))
            return Response<Guid>.Error(request.Id, "AI connection not found.");

        request.ApplyTo(dataset);

        await DatasetRepository.UpdateAsync(dataset, cancellationToken);

        return Response<Guid>.Success(dataset.Id);
    }
}

/// <summary>
/// Deletes a dataset with its runs. Recorded usage stays.
/// </summary>
public record DeleteAiEvalDatasetCommand : ICommand<Guid>
{
    /// <summary>Id of the dataset.</summary>
    public Guid DatasetId { get; set; }
}

/// <summary>
/// Handles dataset deletion.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.DeleteAiEvalDataset)]
public record DeleteAiEvalDatasetCommandHandler(IMilvaionRepositoryBase<AiEvalDataset> DatasetRepository) : IInterceptable, ICommandHandler<DeleteAiEvalDatasetCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteAiEvalDatasetCommand request, CancellationToken cancellationToken)
    {
        var dataset = await DatasetRepository.GetByIdAsync(request.DatasetId, cancellationToken: cancellationToken);

        if (dataset is null)
            return Response<Guid>.Error(request.DatasetId, "Dataset not found.");

        await DatasetRepository.DeleteAsync(dataset, cancellationToken: cancellationToken);

        return Response<Guid>.Success(request.DatasetId);
    }
}

/// <summary>
/// Checks shared by the commands.
/// </summary>
internal static class AiEvalConnections
{
    /// <summary>
    /// Whether the current project has every connection.
    /// </summary>
    public static async Task<bool> HasConnectionsAsync(this IMilvaionDbContextAccessor dbContextAccessor, IEnumerable<Guid?> connectionIds, CancellationToken cancellationToken)
    {
        var ids = connectionIds.OfType<Guid>().Distinct().ToList();

        return ids.Count == 0 || await dbContextAccessor.GetDbContext().Set<AiConnection>().CountAsync(c => ids.Contains(c.Id), cancellationToken) == ids.Count;
    }
}
