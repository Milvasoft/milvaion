using FluentValidation;
using Milvaion.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Secrets;

/// <summary>
/// Creates a database secret in the current project.
/// </summary>
public record CreateSecretCommand : ICommand<Guid>
{
    /// <summary>Name used in references: letters, digits, dot, dash, underscore. Case-insensitive.</summary>
    public string Name { get; set; }

    /// <summary>What the secret is for.</summary>
    public string Description { get; set; }

    /// <summary>The secret value. Stored encrypted and never returned.</summary>
    [LogMasked]
    public string Value { get; set; }

    /// <inheritdoc/>
    public override string ToString() => $"{nameof(CreateSecretCommand)} {{ Name = {Name} }}";
}

/// <summary>
/// Secret creation validations.
/// </summary>
public sealed class CreateSecretCommandValidator : AbstractValidator<CreateSecretCommand>
{
    ///<inheritdoc cref="CreateSecretCommandValidator"/>
    public CreateSecretCommandValidator()
    {
        RuleFor(c => c.Name).NotEmpty().WithMessage("Name is required.")
                            .Must(n => SecretRules.NamePattern().IsMatch(n ?? string.Empty))
                            .WithMessage("Name may contain letters, digits, '.', '-' and '_', must start with a letter or digit and be at most 100 characters.");

        RuleFor(c => c.Description).MaximumLength(500).WithMessage("Description must be at most 500 characters.");
        RuleFor(c => c.Value).NotEmpty().WithMessage("Value is required.");
        RuleFor(c => c.Value).MaximumLength(SecretRules.MaxValueLength).WithMessage($"Value must be at most {SecretRules.MaxValueLength} characters.");
    }
}

/// <summary>
/// Handles secret creation.
/// </summary>
/// <remarks>
/// Deliberately without the [Log] interceptor: the request carries the plain value.
/// </remarks>
[UserActivityTrack(UserActivity.CreateSecret, RecordRequest = false)]
public record CreateSecretCommandHandler(IMilvaionRepositoryBase<ProjectSecret> SecretRepository, ISecretCipher Cipher, IProjectContext ProjectContext) : IInterceptable, ICommandHandler<CreateSecretCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(CreateSecretCommand request, CancellationToken cancellationToken)
    {
        if (!Cipher.IsConfigured)
            return Response<Guid>.Error(default, "Database secrets are not enabled: the server has no encryption key (MilvaionConfig:Secrets:Database:EncryptionKey).");

        if (ProjectContext?.Kind != ProjectScopeKind.Resolved)
            return Response<Guid>.Error(default, "Select a project before creating a secret.");

        var name = request.Name.Trim().ToLowerInvariant();

        var nameTaken = await SecretRepository.GetFirstOrDefaultAsync(s => s.Name == name,
                                                                      projection: s => new ProjectSecret { Id = s.Id },
                                                                      cancellationToken: cancellationToken);

        if (nameTaken is not null)
            return Response<Guid>.Error(default, $"A secret named '{name}' already exists in this project.");

        var projectId = ProjectContext.ProjectId;
        var (encrypted, keyId) = Cipher.Encrypt(request.Value, ISecretCipher.ContextFor(projectId, name));

        var secret = new ProjectSecret
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            Name = name,
            Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim(),
            EncryptedValue = encrypted,
            KeyId = keyId
        };

        await SecretRepository.AddAsync(secret, cancellationToken);

        return Response<Guid>.Success(secret.Id);
    }
}
