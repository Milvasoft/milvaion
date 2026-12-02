using FluentValidation;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Ai.Connections;

/// <summary>
/// Deletes an AI connection. The secret that holds its key stays.
/// </summary>
public record DeleteAiConnectionCommand : ICommand<Guid>
{
    /// <summary>Id of the connection.</summary>
    public Guid ConnectionId { get; set; }
}

/// <summary>
/// Connection deletion validations.
/// </summary>
public sealed class DeleteAiConnectionCommandValidator : AbstractValidator<DeleteAiConnectionCommand>
{
    ///<inheritdoc cref="DeleteAiConnectionCommandValidator"/>
    public DeleteAiConnectionCommandValidator() => RuleFor(c => c.ConnectionId).NotEmpty().WithMessage("Connection id is required.");
}

/// <summary>
/// Handles connection deletion.
/// </summary>
[Log]
[UserActivityTrack(UserActivity.DeleteAiConnection)]
public record DeleteAiConnectionCommandHandler(IMilvaionRepositoryBase<AiConnection> ConnectionRepository) : IInterceptable, ICommandHandler<DeleteAiConnectionCommand, Guid>
{
    /// <inheritdoc/>
    public async Task<Response<Guid>> Handle(DeleteAiConnectionCommand request, CancellationToken cancellationToken)
    {
        var connection = await ConnectionRepository.GetByIdAsync(request.ConnectionId, cancellationToken: cancellationToken);

        if (connection is null)
            return Response<Guid>.Error(request.ConnectionId, "AI connection not found.");

        await ConnectionRepository.DeleteAsync(connection, cancellationToken: cancellationToken);

        return Response<Guid>.Success(request.ConnectionId);
    }
}
