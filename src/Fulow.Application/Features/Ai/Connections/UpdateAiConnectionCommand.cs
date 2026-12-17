using FluentValidation;
using Microsoft.AspNetCore.Http;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Fulow.Application.Features.Ai.Connections;

/// <summary>
/// Replaces the settings of an AI connection. The name cannot change: jobs refer to it. Changing the
/// provider, base URL or secret needs <see cref="AiConnectionSecretAccess.RequiredPermission"/> too.
/// </summary>
public record UpdateAiConnectionCommand : AiConnectionFields, ICommand<Guid>
{
    /// <summary>Id of the connection.</summary>
    public Guid Id { get; set; }
}

/// <summary>
/// Connection update validations.
/// </summary>
public sealed class UpdateAiConnectionCommandValidator : AiConnectionFieldsValidator<UpdateAiConnectionCommand>
{
    ///<inheritdoc cref="UpdateAiConnectionCommandValidator"/>
    public UpdateAiConnectionCommandValidator() => RuleFor(c => c.Id).NotEmpty().WithMessage("Connection id is required.");
}

/// <summary>
/// Handles connection updates.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.UpdateAiConnection, RecordRequest = false)]
public record UpdateAiConnectionCommandHandler(IFulowRepositoryBase<AiConnection> ConnectionRepository,
                                               IFulowRepositoryBase<ProjectSecret> SecretRepository,
                                               IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<UpdateAiConnectionCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(UpdateAiConnectionCommand request, CancellationToken cancellationToken)
    {
        var connection = await ConnectionRepository.GetByIdAsync(request.Id, cancellationToken: cancellationToken);

        if (connection is null)
            return Response<Guid>.Error(request.Id, "AI connection not found.");

        // Before anything else, so the answer does not tell which secrets exist.
        if (request.ChangesSecretTarget(connection) && !HttpContextAccessor.CanChooseSecretTarget())
            return Response<Guid>.Error(request.Id, AiConnectionSecretAccess.MissingPermissionMessage);

        if (!await SecretRepository.HasSecretAsync(request.NormalizedSecretName, cancellationToken))
            return Response<Guid>.Error(request.Id, $"This project has no secret named '{request.NormalizedSecretName}'. Create it on the Secrets page first.");

        // Before the fields change: it compares them with the stored ones.
        if (request.ApplyPrivateAddress(connection, isNew: false, HttpContextAccessor.CanAllowPrivateAddress()) is { } refused)
            return Response<Guid>.Error(request.Id, refused);

        request.ApplyTo(connection);

        await AiConnectionFields.KeepQuickStepsUniqueAsync(ConnectionRepository, connection, cancellationToken);
        await ConnectionRepository.UpdateAsync(connection, cancellationToken);

        return Response<Guid>.Success(connection.Id);
    }
}
