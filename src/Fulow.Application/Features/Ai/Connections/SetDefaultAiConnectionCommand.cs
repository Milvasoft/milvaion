using FluentValidation;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Fulow.Application.Features.Ai.Connections;

/// <summary>
/// Makes a connection the project's default: the one picked where the user has not chosen another. The previous default
/// stops being it.
/// </summary>
public record SetDefaultAiConnectionCommand : ICommand<Guid>
{
    /// <summary>Id of the connection.</summary>
    public Guid ConnectionId { get; set; }
}

/// <summary>
/// Default connection validations.
/// </summary>
public sealed class SetDefaultAiConnectionCommandValidator : AbstractValidator<SetDefaultAiConnectionCommand>
{
    ///<inheritdoc cref="SetDefaultAiConnectionCommandValidator"/>
    public SetDefaultAiConnectionCommandValidator() => RuleFor(c => c.ConnectionId).NotEmpty().WithMessage("Connection id is required.");
}

/// <summary>
/// Handles the choice of the default connection.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.UpdateAiConnection)]
public record SetDefaultAiConnectionCommandHandler(IFulowRepositoryBase<AiConnection> ConnectionRepository) : IInterceptable, ICommandHandler<SetDefaultAiConnectionCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(SetDefaultAiConnectionCommand request, CancellationToken cancellationToken)
    {
        var connection = await ConnectionRepository.GetByIdAsync(request.ConnectionId, cancellationToken: cancellationToken);

        if (connection is null)
            return Response<Guid>.Error(request.ConnectionId, "AI connection not found.");

        if (!connection.IsEnabled)
            return Response<Guid>.Error(request.ConnectionId, "A disabled connection cannot be the default. Enable it first.");

        foreach (var other in await ConnectionRepository.GetAllAsync<AiConnection>(condition: c => c.IsDefault && c.Id != connection.Id, projection: null, cancellationToken: cancellationToken))
        {
            other.IsDefault = false;
            await ConnectionRepository.UpdateAsync(other, cancellationToken);
        }

        connection.IsDefault = true;
        await ConnectionRepository.UpdateAsync(connection, cancellationToken);

        return Response<Guid>.Success(connection.Id);
    }
}
