using FluentValidation;
using Microsoft.AspNetCore.Http;
using Milvaion.Ai;
using Milvaion.Application.Dtos.AiFailureAnalysisDtos;
using Milvaion.Application.Features.Ai.Connections;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Ai.Summaries;

/// <summary>
/// Sends the previewed data to the connection the user picked and returns the summary.
/// </summary>
public record SummarizeCommand : AiSummaryRequest, ICommand<AiFailureAnalysisDto>
{
    /// <summary>Id of the connection to use.</summary>
    public Guid ConnectionId { get; set; }

    /// <summary>Hash of the preview the user saw.</summary>
    public string PreviewHash { get; set; }
}

/// <summary>
/// Summary validations.
/// </summary>
public sealed class SummarizeCommandValidator : AiSummaryRequestValidator<SummarizeCommand>
{
    ///<inheritdoc cref="SummarizeCommandValidator"/>
    public SummarizeCommandValidator()
    {
        RuleFor(c => c.ConnectionId).NotEmpty().WithMessage("Connection id is required.");
        RuleFor(c => c.PreviewHash).NotEmpty().WithMessage("Preview what will be sent first.");
        RuleFor(c => c).Must(c => c.Kind != AiSummaryKind.Logs || (c.Since != null && c.Until != null)).WithMessage("The time range of the preview is required.");
    }
}

/// <summary>
/// Handles the summary.
/// </summary>
[UserActivityTrack(UserActivity.SummarizeWithAi)]
public record SummarizeCommandHandler(SummarySource Source,
                                      IMilvaionRepositoryBase<AiConnection> ConnectionRepository,
                                      IAiConnectionClient AiConnectionClient,
                                      ISecretMasker SecretMasker,
                                      IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<SummarizeCommand, AiFailureAnalysisDto>
{
    // Room for models that reason before they answer.
    private const int _maxTokens = 8192;

    /// <inheritdoc/>
    public async Task<Response<AiFailureAnalysisDto>> Handle(SummarizeCommand request, CancellationToken cancellationToken)
    {
        if (!HttpContextAccessor.CallerHolds(PermissionCatalog.ScheduledJobManagement.Detail))
            return Response<AiFailureAnalysisDto>.Error(default, PreviewSummaryQueryHandler.MissingPermissionMessage);

        var connection = await ConnectionRepository.GetByIdAsync(request.ConnectionId, cancellationToken: cancellationToken);

        if (connection is null)
            return Response<AiFailureAnalysisDto>.Error(default, "AI connection not found.");

        var prompt = await Source.CollectAsync(request with { Since = request.Since?.ToUniversalTime(), Until = request.Until?.ToUniversalTime() }, cancellationToken);

        if (prompt is null)
            return Response<AiFailureAnalysisDto>.Error(default, PreviewSummaryQueryHandler.NothingMessage);

        // Only what the user has seen is sent.
        if (prompt.Hash != request.PreviewHash)
            return Response<AiFailureAnalysisDto>.Error(default, "The data changed since it was shown. Review what will be sent again.");

        try
        {
            var completion = await AiConnectionClient.CompleteAsync(connection,
                                                                    new AiCompletionRequest { SystemPrompt = prompt.Instructions, Prompt = prompt.Prompt, MaxTokens = _maxTokens },
                                                                    new AiCallContext
                                                                    {
                                                                        Operation = request.Kind == AiSummaryKind.Report ? "report-summary" : "log-summary",
                                                                        UserName = HttpContextAccessor.HttpContext?.User?.Identity?.Name
                                                                    },
                                                                    cancellationToken);

            return Response<AiFailureAnalysisDto>.Success(new AiFailureAnalysisDto
            {
                Text = SecretMasker.Mask(completion.Text),
                Model = completion.Model,
                CutOff = completion.StopReason == "max_tokens",
                InputTokens = completion.InputTokens,
                OutputTokens = completion.OutputTokens
            });
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Some providers repeat the key in their error.
            return Response<AiFailureAnalysisDto>.Error(default, SecretMasker.Mask(ex is AiProviderException or SecretResolutionException ? ex.Message : $"The provider could not be called ({ex.GetType().Name})."));
        }
    }
}
