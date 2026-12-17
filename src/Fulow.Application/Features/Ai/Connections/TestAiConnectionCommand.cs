using FluentValidation;
using Microsoft.AspNetCore.Http;
using Fulow.Ai;
using Fulow.Application.Dtos.AiConnectionDtos;
using Fulow.Application.Interfaces.Ai;
using Fulow.Application.Interfaces.Secrets;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using System.Diagnostics;

namespace Fulow.Application.Features.Ai.Connections;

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
public record TestAiConnectionCommandHandler(IFulowRepositoryBase<AiConnection> ConnectionRepository,
                                             ISecretMasker SecretMasker,
                                             IAiConnectionClient AiConnectionClient,
                                             IHttpContextAccessor HttpContextAccessor) : IInterceptable, ICommandHandler<TestAiConnectionCommand, AiConnectionTestResultDto>
{
    private const int _timeoutSeconds = 30;

    // Room for models that reason before they answer; the answer itself is one word.
    private const int _maxTokens = 512;

    private static readonly AiToolDefinition _probeTool = new("get_weather", "Returns the current weather of a city.",
                                                              """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""");

    private async Task<bool> CallsToolAsync(AiConnection connection, CancellationToken cancellationToken)
    {
        try
        {
            var completion = await AiConnectionClient.CompleteAsync(connection,
                                                                    new AiCompletionRequest
                                                                    {
                                                                        SystemPrompt = "Use the tools you are given.",
                                                                        Prompt = "What is the weather in Paris now? Use the tool.",
                                                                        Tools = [_probeTool],
                                                                        MaxTokens = _maxTokens
                                                                    },
                                                                    new AiCallContext
                                                                    {
                                                                        Operation = "connection-test",
                                                                        UserName = HttpContextAccessor.HttpContext?.User?.Identity?.Name,
                                                                        TimeoutSeconds = _timeoutSeconds,
                                                                        AllowDisabled = true
                                                                    },
                                                                    cancellationToken);

            return completion.ToolCalls.Any(c => c.Name == _probeTool.Name && c.Arguments?.Contains("Paris", StringComparison.OrdinalIgnoreCase) == true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    // The connection with one way of calling tools, for the test only; nothing is saved.
    private static AiConnection Copy(AiConnection c, bool json) => new()
    {
        Id = c.Id,
        ProjectId = c.ProjectId,
        Name = c.Name,
        Provider = c.Provider,
        BaseUrl = c.BaseUrl,
        DefaultModel = c.DefaultModel,
        Models = [.. c.Models ?? []],
        SecretName = c.SecretName,
        InputPricePerMillion = c.InputPricePerMillion,
        OutputPricePerMillion = c.OutputPricePerMillion,
        CachedInputPricePerMillion = c.CachedInputPricePerMillion,
        CacheWritePricePerMillion = c.CacheWritePricePerMillion,
        IsEnabled = c.IsEnabled,
        AllowPrivateAddress = c.AllowPrivateAddress,
        JsonToolCalls = json,
    };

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

            var result = new AiConnectionTestResultDto
            {
                Succeeded = true,
                Model = completion.Model,
                DurationMs = stopwatch.ElapsedMilliseconds,
                InputTokens = completion.InputTokens,
                OutputTokens = completion.OutputTokens,
                Profile = AiModelProfileDto.From(connection.Profile())
            };

            // Whether the model calls tools itself, and if not, whether it can through JSON answers.
            result.NativeTools = await CallsToolAsync(Copy(connection, json: false), cancellationToken);
            result.JsonTools = result.NativeTools == true ? null : await CallsToolAsync(Copy(connection, json: true), cancellationToken);

            return Response<AiConnectionTestResultDto>.Success(result);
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
