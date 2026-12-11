using FluentValidation;
using Milvaion.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Secrets;

/// <summary>
/// Changes the description and, optionally, the value of a database secret. The name cannot change: jobs refer to it.
/// </summary>
public record UpdateSecretCommand : ICommand<Guid>
{
    /// <summary>Id of the secret.</summary>
    public Guid Id { get; set; }

    /// <summary>What the secret is for.</summary>
    public string Description { get; set; }

    /// <summary>New value. Empty keeps the current value.</summary>
    [LogMasked]
    public string Value { get; set; }

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(UpdateSecretCommand)} {{ Id = {Id}, ValueChanged = {!string.IsNullOrEmpty(Value)} }}";
}

/// <summary>
/// Secret update validations.
/// </summary>
public sealed class UpdateSecretCommandValidator : AbstractValidator<UpdateSecretCommand>
{
    ///<inheritdoc cref="UpdateSecretCommandValidator"/>
    public UpdateSecretCommandValidator()
    {
        RuleFor(c => c.Id).NotEmpty().WithMessage("Secret id is required.");

        RuleFor(c => c.Description).MaximumLength(500).WithMessage("Description must be at most 500 characters.");
        RuleFor(c => c.Value).MaximumLength(SecretRules.MaxValueLength).WithMessage($"Value must be at most {SecretRules.MaxValueLength} characters.");
    }
}

/// <summary>
/// Handles secret updates. A new value applies to jobs dispatched after the resolver cache expires (60 seconds by default).
/// </summary>
/// <remarks>
/// Deliberately without the [Log] interceptor: the request may carry the plain value.
/// </remarks>
[UserActivityTrack(UserActivity.UpdateSecret, RecordRequest = false)]
public record UpdateSecretCommandHandler(IMilvaionRepositoryBase<ProjectSecret> SecretRepository, ISecretCipher Cipher) : IInterceptable, ICommandHandler<UpdateSecretCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(UpdateSecretCommand request, CancellationToken cancellationToken)
    {
        var secret = await SecretRepository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (secret is null)
            return Response<Guid>.Error(request.Id, "Secret not found.");

        secret.Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();

        if (!string.IsNullOrEmpty(request.Value))
        {
            if (!Cipher.IsConfigured)
                return Response<Guid>.Error(request.Id, "Database secrets are not enabled: the server has no encryption key (MilvaionConfig:Secrets:Database:EncryptionKey).");

            (secret.EncryptedValue, secret.KeyId) = Cipher.Encrypt(request.Value, ISecretCipher.ContextFor(secret.ProjectId, secret.Name));
        }

        await SecretRepository.UpdateAsync(secret, cancellationToken);

        return Response<Guid>.Success(secret.Id);
    }
}
