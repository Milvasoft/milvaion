using FluentValidation;
using Microsoft.AspNetCore.Http;
using Fulow.Application.Features.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Fulow.Application.Features.Ai.Connections;

/// <summary>
/// Creates an AI connection in the current project. Needs <see cref="AiConnectionSecretAccess.RequiredPermission"/> too.
/// </summary>
public record CreateAiConnectionCommand : AiConnectionFields, ICommand<Guid>
{
    /// <summary>Name jobs use: letters, digits, dot, dash, underscore. Case-insensitive.</summary>
    public string Name { get; set; }
}

/// <summary>
/// Connection creation validations.
/// </summary>
public sealed class CreateAiConnectionCommandValidator : AiConnectionFieldsValidator<CreateAiConnectionCommand>
{
    ///<inheritdoc cref="CreateAiConnectionCommandValidator"/>
    public CreateAiConnectionCommandValidator() => RuleFor(c => c.Name).NotEmpty().WithMessage("Name is required.")
                                                                       .Must(n => SecretRules.NamePattern().IsMatch(n ?? string.Empty))
                                                                       .WithMessage("Name may contain letters, digits, '.', '-' and '_', must start with a letter or digit and be at most 100 characters.");
}

/// <summary>
/// Handles connection creation.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.CreateAiConnection, RecordRequest = false)]
public record CreateAiConnectionCommandHandler(IFulowRepositoryBase<AiConnection> ConnectionRepository,
                                               IFulowRepositoryBase<ProjectSecret> SecretRepository,
                                               IProjectContext ProjectContext,
                                               IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<CreateAiConnectionCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(CreateAiConnectionCommand request, CancellationToken cancellationToken)
    {
        if (!HttpContextAccessor.CanChooseSecretTarget())
            return Response<Guid>.Error(default, AiConnectionSecretAccess.MissingPermissionMessage);

        if (ProjectContext?.Kind != ProjectScopeKind.Resolved)
            return Response<Guid>.Error(default, "Select a project before creating an AI connection.");

        var name = request.Name.Trim().ToLowerInvariant();

        var nameTaken = await ConnectionRepository.GetFirstOrDefaultAsync(c => c.Name == name,
                                                                          projection: c => new AiConnection { Id = c.Id },
                                                                          cancellationToken: cancellationToken);

        if (nameTaken is not null)
            return Response<Guid>.Error(default, $"An AI connection named '{name}' already exists in this project.");

        if (!await SecretRepository.HasSecretAsync(request.NormalizedSecretName, cancellationToken))
            return Response<Guid>.Error(default, $"This project has no secret named '{request.NormalizedSecretName}'. Create it on the Secrets page first.");

        var connection = new AiConnection { Id = Guid.CreateVersion7(), ProjectId = ProjectContext.ProjectId, Name = name };

        if (request.ApplyPrivateAddress(connection, isNew: true, HttpContextAccessor.CanAllowPrivateAddress()) is { } refused)
            return Response<Guid>.Error(default, refused);

        request.ApplyTo(connection);

        // The first connection of a project is its default until another is chosen.
        connection.IsDefault = connection.IsEnabled && await ConnectionRepository.GetFirstOrDefaultAsync(projection: c => new AiConnection { Id = c.Id }, cancellationToken: cancellationToken) is null;

        await AiConnectionFields.KeepQuickStepsUniqueAsync(ConnectionRepository, connection, cancellationToken);
        await ConnectionRepository.AddAsync(connection, cancellationToken);

        return Response<Guid>.Success(connection.Id);
    }
}
