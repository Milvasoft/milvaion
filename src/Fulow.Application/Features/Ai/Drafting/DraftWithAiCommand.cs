using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Fulow.Ai;
using Fulow.Application.Dtos.AiDraftDtos;
using Fulow.Application.Features.Ai.Connections;
using Fulow.Application.Features.Apps;
using Fulow.Application.Interfaces.Ai;
using Fulow.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using System.Text.Json.Nodes;

namespace Fulow.Application.Features.Ai.Drafting;

/// <summary>
/// Sends the previewed text to the connection the user picked and returns the draft with the problems the validators found.
/// Nothing is saved or applied.
/// </summary>
public record DraftWithAiCommand : AiDraftRequest, ICommand<AiDraftDto>
{
    /// <summary>Id of the connection to use.</summary>
    public Guid ConnectionId { get; set; }

    /// <summary>Hash of the preview the user saw.</summary>
    public string PreviewHash { get; set; }
}

/// <summary>
/// Draft validations.
/// </summary>
public sealed class DraftWithAiCommandValidator : AbstractValidator<DraftWithAiCommand>
{
    ///<inheritdoc cref="DraftWithAiCommandValidator"/>
    public DraftWithAiCommandValidator()
    {
        AiDraftRequestRules.Apply(this);
        RuleFor(c => c.ConnectionId).NotEmpty().WithMessage("Connection id is required.");
        RuleFor(c => c.PreviewHash).NotEmpty().WithMessage("Preview what will be sent first.");
    }
}

/// <summary>
/// Handles the draft.
/// </summary>
public record DraftWithAiCommandHandler(AiDraftSource Source,
                                        IFulowRepositoryBase<AiConnection> ConnectionRepository,
                                        IFulowDbContextAccessor DbContextAccessor,
                                        IAiConnectionClient AiConnectionClient,
                                        ISecretMasker SecretMasker,
                                        IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<DraftWithAiCommand, AiDraftDto>
{
    // Whole workflows are long, and some models reason before they answer.
    private const int _maxTokens = 16_384;

    /// <summary>
    /// The permission a kind needs besides using AI, as an error message; null when the caller holds it. A fix reads the
    /// data of an execution, the others read jobs and workflows.
    /// </summary>
    internal static string MissingPermission(AiDraftKind kind, IHttpContextAccessor httpContextAccessor)
    {
        var permission = kind == AiDraftKind.Fix ? PermissionCatalog.ScheduledJobManagement.Detail : PermissionCatalog.WorkflowManagement.Detail;

        return httpContextAccessor.CallerHolds(permission) ? null : $"The '{permission}' permission is required for this draft.";
    }

    /// <inheritdoc/>
    public async Task<Response<AiDraftDto>> Handle(DraftWithAiCommand request, CancellationToken cancellationToken)
    {
        if (MissingPermission(request.Kind, HttpContextAccessor) is { } missing)
            return Response<AiDraftDto>.Error(default, missing);

        var connection = await ConnectionRepository.GetByIdAsync(request.ConnectionId, cancellationToken: cancellationToken);

        if (connection is null)
            return Response<AiDraftDto>.Error(default, "AI connection not found.");

        var (prompt, context, error) = await Source.BuildAsync(request, cancellationToken);

        if (error != null)
            return Response<AiDraftDto>.Error(default, error);

        // Only what the user has seen is sent.
        if (prompt.Hash != request.PreviewHash)
            return Response<AiDraftDto>.Error(default, "What would be sent changed since it was shown. Review it again.");

        AiCompletion completion;

        try
        {
            completion = await AiConnectionClient.CompleteAsync(connection,
                                                                new AiCompletionRequest { SystemPrompt = prompt.Instructions, Prompt = prompt.Prompt, MaxTokens = _maxTokens },
                                                                new AiCallContext
                                                                {
                                                                    Operation = $"draft-{request.Kind.ToString().ToLowerInvariant()}",
                                                                    UserName = HttpContextAccessor.HttpContext?.User?.Identity?.Name,
                                                                    OccurrenceId = context.OccurrenceId,
                                                                    WorkflowId = context.WorkflowId,
                                                                    WorkflowRunId = context.WorkflowRunId,
                                                                    WorkflowStepId = context.WorkflowStepId,
                                                                    TimeoutSeconds = 300
                                                                },
                                                                cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            // Some providers repeat the key in their error.
            return Response<AiDraftDto>.Error(default, SecretMasker.Mask(ex is AiProviderException or SecretResolutionException ? ex.Message : $"The provider could not be called ({ex.GetType().Name})."));
        }

        var output = AiDraftOutput.Parse(SecretMasker.Mask(completion.Text), request.Kind);
        var cutOff = completion.StopReason == "max_tokens";

        if (cutOff)
            output.Errors.Insert(0, "The answer was cut off at the token limit; the draft may be incomplete.");

        if (request.Kind == AiDraftKind.App && output.Errors.Count == 0)
            output.Errors.AddRange(await MissingWorkflowsAsync(output.Content, cancellationToken));

        return Response<AiDraftDto>.Success(new AiDraftDto
        {
            Explanation = output.Explanation,
            Content = output.Content,
            Errors = output.Errors,
            Model = completion.Model,
            CutOff = cutOff,
            InputTokens = completion.InputTokens,
            OutputTokens = completion.OutputTokens
        });
    }

    /// <summary>
    /// The workflows and jobs an app page names that are not in the project, as the app's own save checks them.
    /// </summary>
    private async Task<List<string>> MissingWorkflowsAsync(string content, CancellationToken cancellationToken)
    {
        var page = AppDefinition.Parse(JsonNode.Parse(content), out _);
        var ids = page?.WorkflowIds().ToList() ?? [];
        var jobIds = page?.JobIds().ToList() ?? [];
        var db = DbContextAccessor.GetDbContext();
        var found = ids.Count == 0 ? [] : await db.Set<Workflow>().AsNoTracking().Where(w => ids.Contains(w.Id)).Select(w => w.Id).ToListAsync(cancellationToken);
        var foundJobs = jobIds.Count == 0 ? [] : await db.Set<ScheduledJob>().AsNoTracking().Where(j => jobIds.Contains(j.Id)).Select(j => j.Id).ToListAsync(cancellationToken);

        return [.. ids.Except(found).Select(id => $"The workflow {id} is not in this project."), .. jobIds.Except(foundJobs).Select(id => $"The job {id} is not in this project.")];
    }
}
