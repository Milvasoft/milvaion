using FluentValidation;
using Microsoft.AspNetCore.Http;
using Milvaion.Application.Dtos.AiDraftDtos;
using Milvaion.Application.Features.Ai.Connections;
using Milvaion.Application.Features.Ai.FailureAnalysis;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Ai.Drafting;

/// <summary>
/// Shows what a draft would send, word for word. Sends nothing.
/// </summary>
public record PreviewAiDraftQuery : AiDraftRequest, IQuery<AiDraftPreviewDto>;

/// <summary>
/// Preview validations.
/// </summary>
public sealed class PreviewAiDraftQueryValidator : AbstractValidator<PreviewAiDraftQuery>
{
    ///<inheritdoc cref="PreviewAiDraftQueryValidator"/>
    public PreviewAiDraftQueryValidator() => AiDraftRequestRules.Apply(this);
}

/// <summary>
/// Handles the preview.
/// </summary>
public class PreviewAiDraftQueryHandler(AiDraftSource source, IMilvaionDbContextAccessor dbContextAccessor, IHttpContextAccessor httpContextAccessor) : IInterceptable, IQueryHandler<PreviewAiDraftQuery, AiDraftPreviewDto>
{
    /// <inheritdoc/>
    public async Task<Response<AiDraftPreviewDto>> Handle(PreviewAiDraftQuery request, CancellationToken cancellationToken)
    {
        if (DraftWithAiCommandHandler.MissingPermission(request.Kind, httpContextAccessor) is { } missing)
            return Response<AiDraftPreviewDto>.Error(default, missing);

        var (prompt, _, error) = await source.BuildAsync(request, cancellationToken);

        if (error != null)
            return Response<AiDraftPreviewDto>.Error(default, error);

        var preview = await prompt.ToPreviewAsync(dbContextAccessor, cancellationToken);

        return Response<AiDraftPreviewDto>.Success(new AiDraftPreviewDto
        {
            SystemPrompt = preview.SystemPrompt,
            Prompt = preview.Prompt,
            Hash = preview.Hash,
            Truncated = preview.Truncated,
            Connections = preview.Connections
        });
    }
}
