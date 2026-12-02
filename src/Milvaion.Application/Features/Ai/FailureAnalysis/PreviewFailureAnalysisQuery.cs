using FluentValidation;
using Microsoft.AspNetCore.Http;
using Milvaion.Application.Dtos.AiFailureAnalysisDtos;
using Milvaion.Application.Features.Ai.Connections;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Ai.FailureAnalysis;

/// <summary>
/// Shows what an analysis of a failed execution would send. Sends nothing.
/// </summary>
public record PreviewFailureAnalysisQuery : IQuery<AiFailureAnalysisPreviewDto>
{
    /// <summary>Id of the execution.</summary>
    public Guid OccurrenceId { get; set; }
}

/// <summary>
/// Preview validations.
/// </summary>
public sealed class PreviewFailureAnalysisQueryValidator : AbstractValidator<PreviewFailureAnalysisQuery>
{
    ///<inheritdoc cref="PreviewFailureAnalysisQueryValidator"/>
    public PreviewFailureAnalysisQueryValidator() => RuleFor(q => q.OccurrenceId).NotEmpty().WithMessage("Execution id is required.");
}

/// <summary>
/// Handles the preview.
/// </summary>
public class PreviewFailureAnalysisQueryHandler(FailureAnalysisSource source, IMilvaionDbContextAccessor dbContextAccessor, IHttpContextAccessor httpContextAccessor) : IInterceptable, IQueryHandler<PreviewFailureAnalysisQuery, AiFailureAnalysisPreviewDto>
{
    internal const string MissingPermissionMessage = $"The '{PermissionCatalog.ScheduledJobManagement.Detail}' permission is required to analyse an execution.";
    internal const string NotFailedMessage = "Only a failed or timed out execution can be analysed.";

    /// <inheritdoc/>
    public async Task<Response<AiFailureAnalysisPreviewDto>> Handle(PreviewFailureAnalysisQuery request, CancellationToken cancellationToken)
    {
        if (!httpContextAccessor.CallerHolds(PermissionCatalog.ScheduledJobManagement.Detail))
            return Response<AiFailureAnalysisPreviewDto>.Error(default, MissingPermissionMessage);

        var data = await source.CollectAsync(request.OccurrenceId, cancellationToken);

        if (data is null)
            return Response<AiFailureAnalysisPreviewDto>.Error(default, "Execution not found.");

        if (data.Prompt is null)
            return Response<AiFailureAnalysisPreviewDto>.Error(default, NotFailedMessage);

        return Response<AiFailureAnalysisPreviewDto>.Success(await data.Prompt.ToPreviewAsync(dbContextAccessor, cancellationToken));
    }
}
