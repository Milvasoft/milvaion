using FluentValidation;
using Microsoft.AspNetCore.Http;
using Milvaion.Application.Features.Ai.Connections;
using Milvaion.Application.Dtos.WorkflowDtos;
using Milvaion.Application.Features.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Types.Structs;

namespace Milvaion.Application.Features.Workflows.WorkflowTriggers;

/// <summary>
/// Lists the webhook triggers of a workflow.
/// </summary>
public record GetWorkflowTriggersQuery : IQuery<List<WorkflowTriggerDto>>
{
    /// <summary>
    /// Workflow id.
    /// </summary>
    public Guid WorkflowId { get; set; }
}

/// <summary>
/// Creates a webhook trigger.
/// </summary>
public record CreateWorkflowTriggerCommand : ICommand<WorkflowTriggerTokenDto>
{
    /// <summary>
    /// The workflow it triggers.
    /// </summary>
    public Guid WorkflowId { get; set; }

    /// <summary>
    /// Name.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// Secret of the project requests are signed with. Null for requests that are not signed.
    /// </summary>
    public string SecretName { get; set; }

    /// <summary>
    /// How long a request waits for the run to finish, in seconds (1 to 60). Null answers right away.
    /// </summary>
    public int? ResponseTimeoutSeconds { get; set; }

    /// <summary>
    /// Requests accepted per minute, by each API instance.
    /// </summary>
    public int RateLimitPerMinute { get; set; } = 60;
}

/// <summary>
/// Changes a webhook trigger. Fields that are not sent stay as they are.
/// </summary>
public record UpdateWorkflowTriggerCommand : ICommand<bool>
{
    /// <summary>
    /// Trigger id.
    /// </summary>
    public Guid TriggerId { get; set; }

    /// <summary>
    /// Name.
    /// </summary>
    public UpdateProperty<string> Name { get; set; }

    /// <summary>
    /// A disabled trigger answers like one that does not exist.
    /// </summary>
    public UpdateProperty<bool> IsEnabled { get; set; }

    /// <summary>
    /// Secret of the project requests are signed with. Null for requests that are not signed.
    /// </summary>
    public UpdateProperty<string> SecretName { get; set; }

    /// <summary>
    /// How long a request waits for the run to finish, in seconds (1 to 60). Null answers right away.
    /// </summary>
    public UpdateProperty<int?> ResponseTimeoutSeconds { get; set; }

    /// <summary>
    /// Requests accepted per minute, by each API instance.
    /// </summary>
    public UpdateProperty<int> RateLimitPerMinute { get; set; }
}

/// <summary>
/// Gives a webhook trigger a new token. The old one stops working right away.
/// </summary>
public record RotateWorkflowTriggerTokenCommand : ICommand<WorkflowTriggerTokenDto>
{
    /// <summary>
    /// Trigger id.
    /// </summary>
    public Guid TriggerId { get; set; }
}

/// <summary>
/// Deletes a webhook trigger.
/// </summary>
public record DeleteWorkflowTriggerCommand : ICommand<bool>
{
    /// <summary>
    /// Trigger id.
    /// </summary>
    public Guid TriggerId { get; set; }
}

/// <summary>
/// Validator for <see cref="CreateWorkflowTriggerCommand"/>.
/// </summary>
public sealed class CreateWorkflowTriggerCommandValidator : AbstractValidator<CreateWorkflowTriggerCommand>
{
    /// <inheritdoc cref="CreateWorkflowTriggerCommandValidator"/>
    public CreateWorkflowTriggerCommandValidator()
    {
        RuleFor(x => x.WorkflowId).NotEmpty();
        RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        RuleFor(x => x.ResponseTimeoutSeconds).InclusiveBetween(1, 60);
        RuleFor(x => x.RateLimitPerMinute).InclusiveBetween(1, 10_000);
    }
}

/// <summary>
/// Validator for <see cref="UpdateWorkflowTriggerCommand"/>.
/// </summary>
public sealed class UpdateWorkflowTriggerCommandValidator : AbstractValidator<UpdateWorkflowTriggerCommand>
{
    /// <inheritdoc cref="UpdateWorkflowTriggerCommandValidator"/>
    public UpdateWorkflowTriggerCommandValidator()
    {
        RuleFor(x => x.TriggerId).NotEmpty();
        RuleFor(x => x.Name.Value).NotEmpty().MaximumLength(100).When(x => x.Name.IsUpdated);
        RuleFor(x => x.ResponseTimeoutSeconds.Value).InclusiveBetween(1, 60).When(x => x.ResponseTimeoutSeconds.IsUpdated);
        RuleFor(x => x.RateLimitPerMinute.Value).InclusiveBetween(1, 10_000).When(x => x.RateLimitPerMinute.IsUpdated);
    }
}

/// <summary>
/// Handles the list.
/// </summary>
public class GetWorkflowTriggersQueryHandler(IMilvaionRepositoryBase<WorkflowTrigger> triggerRepository) : IInterceptable, IQueryHandler<GetWorkflowTriggersQuery, List<WorkflowTriggerDto>>
{
    /// <inheritdoc/>
    public async Task<Response<List<WorkflowTriggerDto>>> Handle(GetWorkflowTriggersQuery request, CancellationToken cancellationToken)
        => Response<List<WorkflowTriggerDto>>.Success([.. (await triggerRepository.GetAllAsync(t => t.WorkflowId == request.WorkflowId, projection: WorkflowTriggerDto.Projection, cancellationToken: cancellationToken)).OrderBy(t => t.Id)]);
}

/// <summary>
/// Handles creation. Without the [Log] interceptor, because the response carries the token.
/// </summary>
[UserActivityTrack(UserActivity.CreateWorkflowTrigger)]
public record CreateWorkflowTriggerCommandHandler(IMilvaionRepositoryBase<WorkflowTrigger> TriggerRepository,
                                                  IMilvaionRepositoryBase<Workflow> WorkflowRepository,
                                                  IMilvaionRepositoryBase<ProjectSecret> SecretRepository,
                                                  IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<CreateWorkflowTriggerCommand, WorkflowTriggerTokenDto>
{
    /// <inheritdoc/>
    public async Task<Response<WorkflowTriggerTokenDto>> Handle(CreateWorkflowTriggerCommand request, CancellationToken cancellationToken)
    {
        var workflow = await WorkflowRepository.GetByIdAsync(request.WorkflowId, projection: w => new Workflow { Id = w.Id, ProjectId = w.ProjectId }, cancellationToken: cancellationToken);

        if (workflow == null)
            return Response<WorkflowTriggerTokenDto>.Error(default, "Workflow not found.");

        var secretName = WorkflowTriggerSecret.Normalize(request.SecretName);

        // Before the secret is looked up, so the answer does not tell which secrets exist.
        if (secretName != null && !HttpContextAccessor.CanChooseSecretTarget())
            return Response<WorkflowTriggerTokenDto>.Error(default, WorkflowTriggerSecret.MissingPermissionMessage);

        if (!await SecretRepository.ExistsAsync(secretName, cancellationToken))
            return Response<WorkflowTriggerTokenDto>.Error(default, WorkflowTriggerSecret.NotFoundMessage);

        var token = WorkflowTriggerToken.Create();

        var trigger = new WorkflowTrigger
        {
            Id = Guid.CreateVersion7(),
            ProjectId = workflow.ProjectId,
            WorkflowId = workflow.Id,
            Name = request.Name.Trim(),
            TokenHash = WorkflowTriggerToken.Hash(token),
            SecretName = secretName,
            ResponseTimeoutSeconds = request.ResponseTimeoutSeconds,
            RateLimitPerMinute = request.RateLimitPerMinute,
        };

        await TriggerRepository.AddAsync(trigger, cancellationToken: cancellationToken);

        return Response<WorkflowTriggerTokenDto>.Success(new WorkflowTriggerTokenDto { Id = trigger.Id, Token = token, Path = WorkflowTriggerToken.GetPath(token) });
    }
}

/// <summary>
/// Handles updates.
/// </summary>
[UserActivityTrack(UserActivity.UpdateWorkflowTrigger)]
public record UpdateWorkflowTriggerCommandHandler(IMilvaionRepositoryBase<WorkflowTrigger> TriggerRepository,
                                                  IMilvaionRepositoryBase<ProjectSecret> SecretRepository,
                                                  IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<UpdateWorkflowTriggerCommand, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(UpdateWorkflowTriggerCommand request, CancellationToken cancellationToken)
    {
        var trigger = await TriggerRepository.GetByIdAsync(request.TriggerId, cancellationToken: cancellationToken);

        if (trigger == null)
            return Response<bool>.Error(false, "Trigger not found.");

        if (request.SecretName.IsUpdated)
        {
            var secretName = WorkflowTriggerSecret.Normalize(request.SecretName.Value);

            // Removing the signature check is a change of the secret too. Checked before anything is changed on the
            // tracked row and before the secret is looked up.
            if (secretName != trigger.SecretName && !HttpContextAccessor.CanChooseSecretTarget())
                return Response<bool>.Error(false, WorkflowTriggerSecret.MissingPermissionMessage);

            if (!await SecretRepository.ExistsAsync(secretName, cancellationToken))
                return Response<bool>.Error(false, WorkflowTriggerSecret.NotFoundMessage);

            trigger.SecretName = secretName;
        }

        if (request.Name.IsUpdated)
            trigger.Name = request.Name.Value.Trim();

        if (request.IsEnabled.IsUpdated)
            trigger.IsEnabled = request.IsEnabled.Value;

        if (request.ResponseTimeoutSeconds.IsUpdated)
            trigger.ResponseTimeoutSeconds = request.ResponseTimeoutSeconds.Value;

        if (request.RateLimitPerMinute.IsUpdated)
            trigger.RateLimitPerMinute = request.RateLimitPerMinute.Value;

        await TriggerRepository.UpdateAsync(trigger, cancellationToken: cancellationToken);

        return Response<bool>.Success(true);
    }
}

/// <summary>
/// Handles rotation. Without the [Log] interceptor, because the response carries the token.
/// </summary>
[UserActivityTrack(UserActivity.RotateWorkflowTriggerToken)]
public record RotateWorkflowTriggerTokenCommandHandler(IMilvaionRepositoryBase<WorkflowTrigger> TriggerRepository) : IInterceptable, ICommandHandler<RotateWorkflowTriggerTokenCommand, WorkflowTriggerTokenDto>
{
    /// <inheritdoc/>
    public async Task<Response<WorkflowTriggerTokenDto>> Handle(RotateWorkflowTriggerTokenCommand request, CancellationToken cancellationToken)
    {
        var trigger = await TriggerRepository.GetByIdAsync(request.TriggerId, cancellationToken: cancellationToken);

        if (trigger == null)
            return Response<WorkflowTriggerTokenDto>.Error(default, "Trigger not found.");

        var token = WorkflowTriggerToken.Create();

        trigger.TokenHash = WorkflowTriggerToken.Hash(token);

        await TriggerRepository.UpdateAsync(trigger, cancellationToken: cancellationToken);

        return Response<WorkflowTriggerTokenDto>.Success(new WorkflowTriggerTokenDto { Id = trigger.Id, Token = token, Path = WorkflowTriggerToken.GetPath(token) });
    }
}

/// <summary>
/// Handles deletion.
/// </summary>
[UserActivityTrack(UserActivity.DeleteWorkflowTrigger)]
public record DeleteWorkflowTriggerCommandHandler(IMilvaionRepositoryBase<WorkflowTrigger> TriggerRepository) : IInterceptable, ICommandHandler<DeleteWorkflowTriggerCommand, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(DeleteWorkflowTriggerCommand request, CancellationToken cancellationToken)
    {
        var trigger = await TriggerRepository.GetByIdAsync(request.TriggerId, cancellationToken: cancellationToken);

        if (trigger == null)
            return Response<bool>.Error(false, "Trigger not found.");

        await TriggerRepository.DeleteAsync(trigger, cancellationToken: cancellationToken);

        return Response<bool>.Success(true);
    }
}

/// <summary>
/// The secret requests are signed with.
/// </summary>
internal static class WorkflowTriggerSecret
{
    public const string NotFoundMessage = "The project has no secret with that name.";

    /// <summary>
    /// A trigger's secret decides who can start the workflow, as a connection's decides where a secret goes.
    /// </summary>
    public const string MissingPermissionMessage = $"The '{AiConnectionSecretAccess.RequiredPermission}' permission is required to choose, change or remove the secret of a trigger.";

    /// <summary>
    /// Secret names are stored in lower case.
    /// </summary>
    public static string Normalize(string name) => string.IsNullOrWhiteSpace(name) ? null : name.Trim().ToLowerInvariant();

    /// <summary>
    /// Whether the current project has the secret. True when there is no name.
    /// </summary>
    public static async Task<bool> ExistsAsync(this IMilvaionRepositoryBase<ProjectSecret> repository, string name, CancellationToken cancellationToken)
        => name == null || (SecretRules.NamePattern().IsMatch(name) && await repository.GetFirstOrDefaultAsync(s => s.Name == name, projection: s => new ProjectSecret { Id = s.Id }, cancellationToken: cancellationToken) != null);
}
