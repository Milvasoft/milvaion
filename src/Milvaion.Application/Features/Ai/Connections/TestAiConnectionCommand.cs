using FluentValidation;
using Microsoft.AspNetCore.Http;
using Milvaion.Ai;
using Milvaion.Application.Dtos.AiConnectionDtos;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using System.Diagnostics;

namespace Milvaion.Application.Features.Ai.Connections;

/// <summary>
/// Sends one short prompt through a saved connection. It calls the provider, so it runs only when a user asks for it.
/// </summary>
public record TestAiConnectionCommand : ICommand<AiConnectionTestResultDto>
{
    /// <summary>Id of the connection.</summary>
    public Guid ConnectionId { get; set; }
}

/// <summary>
/// Connection test validations.
/// </summary>
public sealed class TestAiConnectionCommandValidator : AbstractValidator<TestAiConnectionCommand>
{
    ///<inheritdoc cref="TestAiConnectionCommandValidator"/>
    public TestAiConnectionCommandValidator() => RuleFor(c => c.ConnectionId).NotEmpty().WithMessage("Connection id is required.");
}

/// <summary>
/// Handles the connection test. A disabled connection can be tested, so it can be checked before it is enabled.
/// </summary>
public record TestAiConnectionCommandHandler(IMilvaionRepositoryBase<AiConnection> ConnectionRepository,
                                             ISecretMasker SecretMasker,
                                             IAiConnectionClient AiConnectionClient,
                                             IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<TestAiConnectionCommand, AiConnectionTestResultDto>
{
    private const int _timeoutSeconds = 30;

    // Room for models that reason before they answer; the answer itself is one word.
    private const int _maxTokens = 512;

    /// <inheritdoc/>
    public async Task<Response<AiConnectionTestResultDto>> Handle(TestAiConnectionCommand request, CancellationToken cancellationToken)
    {
        var connection = await ConnectionRepository.GetByIdAsync(request.ConnectionId, cancellationToken: cancellationToken);

        if (connection is null)
            return Response<AiConnectionTestResultDto>.Error(default, "AI connection not found.");

        var stopwatch = Stopwatch.StartNew();

        try
        {
            var completion = await AiConnectionClient.CompleteAsync(connection,
                                                                    new AiCompletionRequest { Prompt = "Reply with the single word OK.", MaxTokens = _maxTokens },
                                                                    new AiCallContext
                                                                    {
                                                                        Operation = "connection-test",
                                                                        UserName = HttpContextAccessor.HttpContext?.User?.Identity?.Name,
                                                                        TimeoutSeconds = _timeoutSeconds,
                                                                        AllowDisabled = true
                                                                    },
                                                                    cancellationToken);

            return Response<AiConnectionTestResultDto>.Success(new AiConnectionTestResultDto
            {
                Succeeded = true,
                Model = completion.Model,
                DurationMs = stopwatch.ElapsedMilliseconds,
                InputTokens = completion.InputTokens,
                OutputTokens = completion.OutputTokens
            });
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return Response<AiConnectionTestResultDto>.Success(new AiConnectionTestResultDto
            {
                Succeeded = false,
                // Some providers repeat the key in their error.
                Error = SecretMasker.Mask(ex is AiProviderException or SecretResolutionException ? ex.Message : $"The provider could not be called ({ex.GetType().Name})."),
                DurationMs = stopwatch.ElapsedMilliseconds
            });
        }
    }
}
