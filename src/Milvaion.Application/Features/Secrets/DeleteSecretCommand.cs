using FluentValidation;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Secrets;

/// <summary>
/// Deletes a database secret. Jobs that still reference it fail at dispatch with a missing secret error.
/// </summary>
public record DeleteSecretCommand : ICommand<Guid>
{
    /// <summary>Id of the secret.</summary>
    public Guid SecretId { get; set; }
}

/// <summary>
/// Secret deletion validations.
/// </summary>
public sealed class DeleteSecretCommandValidator : AbstractValidator<DeleteSecretCommand>
{
    ///<inheritdoc cref="DeleteSecretCommandValidator"/>
    public DeleteSecretCommandValidator() => RuleFor(c => c.SecretId).NotEmpty().WithMessage("Secret id is required.");
}

/// <summary>
/// Handles secret deletion.
/// </summary>
/// <param name="SecretRepository"></param>
[Log]
[UserActivityTrack(UserActivity.DeleteSecret)]
public record DeleteSecretCommandHandler(IMilvaionRepositoryBase<ProjectSecret> SecretRepository) : IInterceptable, ICommandHandler<DeleteSecretCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteSecretCommand request, CancellationToken cancellationToken)
    {
        var secret = await SecretRepository.GetByIdAsync(request.SecretId, cancellationToken: cancellationToken);

        if (secret is null)
            return Response<Guid>.Error(request.SecretId, "Secret not found.");

        await SecretRepository.DeleteAsync(secret, cancellationToken: cancellationToken);

        return Response<Guid>.Success(request.SecretId);
    }
}
