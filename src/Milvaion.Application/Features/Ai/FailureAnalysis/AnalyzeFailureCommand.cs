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

namespace Milvaion.Application.Features.Ai.FailureAnalysis;

/// <summary>
/// Sends the previewed data of a failed execution to the connection the user picked and returns the answer.
/// </summary>
public record AnalyzeFailureCommand : ICommand<AiFailureAnalysisDto>
{
    /// <summary>Id of the execution.</summary>
    public Guid OccurrenceId { get; set; }

    /// <summary>Id of the connection to use.</summary>
    public Guid ConnectionId { get; set; }

    /// <summary>Hash of the preview the user saw.</summary>
    public string PreviewHash { get; set; }
}

/// <summary>
/// Analysis validations.
/// </summary>
public sealed class AnalyzeFailureCommandValidator : AbstractValidator<AnalyzeFailureCommand>
{
    ///<inheritdoc cref="AnalyzeFailureCommandValidator"/>
    public AnalyzeFailureCommandValidator()
    {
        RuleFor(c => c.OccurrenceId).NotEmpty().WithMessage("Execution id is required.");
        RuleFor(c => c.ConnectionId).NotEmpty().WithMessage("Connection id is required.");
        RuleFor(c => c.PreviewHash).NotEmpty().WithMessage("Preview what will be sent first.");
    }
}

/// <summary>
/// Handles the analysis.
/// </summary>
[UserActivityTrack(UserActivity.AnalyzeFailureWithAi)]
public record AnalyzeFailureCommandHandler(FailureAnalysisSource Source,
                                           IMilvaionRepositoryBase<AiConnection> ConnectionRepository,
                                           IAiConnectionClient AiConnectionClient,
                                           ISecretMasker SecretMasker,
                                           IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<AnalyzeFailureCommand, AiFailureAnalysisDto>
{
    // Room for models that reason before they answer.
    private const int _maxTokens = 8192;

    /// <inheritdoc/>
    public async Task<Response<AiFailureAnalysisDto>> Handle(AnalyzeFailureCommand request, CancellationToken cancellationToken)
    {
        if (!HttpContextAccessor.CallerHolds(PermissionCatalog.ScheduledJobManagement.Detail))
            return Response<AiFailureAnalysisDto>.Error(default, PreviewFailureAnalysisQueryHandler.MissingPermissionMessage);

        var connection = await ConnectionRepository.GetByIdAsync(request.ConnectionId, cancellationToken: cancellationToken);

        if (connection is null)
            return Response<AiFailureAnalysisDto>.Error(default, "AI connection not found.");

        var data = await Source.CollectAsync(request.OccurrenceId, cancellationToken);

        if (data is null)
            return Response<AiFailureAnalysisDto>.Error(default, "Execution not found.");

        if (data.Prompt is null)
            return Response<AiFailureAnalysisDto>.Error(default, PreviewFailureAnalysisQueryHandler.NotFailedMessage);

        // Only what the user has seen is sent.
        if (data.Prompt.Hash != request.PreviewHash)
            return Response<AiFailureAnalysisDto>.Error(default, "The data of the execution changed since it was shown. Review what will be sent again.");

        try
        {
            var completion = await AiConnectionClient.CompleteAsync(connection,
                                                                    new AiCompletionRequest { SystemPrompt = FailureAnalysisPrompt.Instructions, Prompt = data.Prompt.Prompt, MaxTokens = _maxTokens },
                                                                    new AiCallContext
                                                                    {
                                                                        Operation = "failure-analysis",
                                                                        UserName = HttpContextAccessor.HttpContext?.User?.Identity?.Name,
                                                                        OccurrenceId = data.OccurrenceId,
                                                                        WorkflowId = data.WorkflowId,
                                                                        WorkflowRunId = data.WorkflowRunId,
                                                                        WorkflowStepId = data.WorkflowStepId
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
