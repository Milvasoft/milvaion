using Microsoft.AspNetCore.Http;
using Milvaion.Application.Dtos.AiFailureAnalysisDtos;
using Milvaion.Application.Features.Ai.Connections;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Ai.Summaries;

/// <summary>
/// Shows what a summary would send. Sends nothing.
/// </summary>
public record PreviewSummaryQuery : AiSummaryRequest, IQuery<AiSummaryPreviewDto>;

/// <summary>
/// Preview validations.
/// </summary>
public sealed class PreviewSummaryQueryValidator : AiSummaryRequestValidator<PreviewSummaryQuery>;

/// <summary>
/// Handles the preview.
/// </summary>
public class PreviewSummaryQueryHandler(SummarySource source, IMilvaionDbContextAccessor dbContextAccessor, IHttpContextAccessor httpContextAccessor) : IInterceptable, IQueryHandler<PreviewSummaryQuery, AiSummaryPreviewDto>
{
    internal const string MissingPermissionMessage = $"The '{PermissionCatalog.ScheduledJobManagement.Detail}' permission is required to summarize logs and reports.";
    internal const string NothingMessage = "There is nothing to summarize.";

    /// <inheritdoc/>
    public async Task<Response<AiSummaryPreviewDto>> Handle(PreviewSummaryQuery request, CancellationToken cancellationToken)
    {
        if (!httpContextAccessor.CallerHolds(PermissionCatalog.ScheduledJobManagement.Detail))
            return Response<AiSummaryPreviewDto>.Error(default, MissingPermissionMessage);

        // Fixed here and sent back with the summary, so both read the same range.
        var until = request.Until?.ToUniversalTime() ?? DateTime.UtcNow.AddSeconds(-30);
        var since = request.Since?.ToUniversalTime() ?? until.AddDays(-1);

        var prompt = await source.CollectAsync(request with { Since = since, Until = until }, cancellationToken);

        if (prompt is null)
            return Response<AiSummaryPreviewDto>.Error(default, NothingMessage);

        var preview = await prompt.ToPreviewAsync(dbContextAccessor, cancellationToken);

        return Response<AiSummaryPreviewDto>.Success(new AiSummaryPreviewDto
        {
            SystemPrompt = preview.SystemPrompt,
            Prompt = preview.Prompt,
            Hash = preview.Hash,
            Truncated = preview.Truncated,
            Connections = preview.Connections,
            Since = since,
            Until = until
        });
    }
}
