using Microsoft.Extensions.Logging;
using Fulow.Ai;
using Fulow.Application.Features.Ai.Connections;
using Fulow.Application.Features.Ai.Usage;
using Fulow.Application.Interfaces.Ai;
using Fulow.Application.Interfaces.Secrets;
using Fulow.Domain;
using Milvasoft.Core.Abstractions;
using Milvasoft.Fulow.Sdk.Utils;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Fulow.Infrastructure.Services.Ai;

/// <inheritdoc cref="IAiConnectionClient"/>
public class AiConnectionClient(IAiClient client, ISecretResolver secretResolver, IAiUsageRecorder usageRecorder, IAiBudgetGuard budgetGuard, ILoggerFactory loggerFactory) : IAiConnectionClient
{
    private readonly IMilvaLogger _logger = loggerFactory.CreateMilvaLogger<AiConnectionClient>();

    /// <inheritdoc/>
    public async Task<AiCompletion> CompleteAsync(AiConnection connection, AiCompletionRequest request, AiCallContext context, CancellationToken cancellationToken = default)
    {
        var config = await PrepareAsync(connection, context, cancellationToken);
        AiCompletion completion = null;

        try
        {
            completion = await client.CompleteAsync(config, request, cancellationToken);

            return completion;
        }
        finally
        {
            // A call that was sent and then given up on may still have been charged.
            if (completion != null || cancellationToken.IsCancellationRequested)
                await RecordAsync(connection, request, completion, context);
        }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiConnection connection, AiCompletionRequest request, AiCallContext context, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var config = await PrepareAsync(connection, context, cancellationToken);
        var answered = false;
        AiCompletion completion = null;

        try
        {
            await foreach (var item in client.StreamAsync(config, request, cancellationToken))
            {
                answered = true;
                completion = item.Completion ?? completion;

                yield return item;
            }
        }
        finally
        {
            if (completion != null || answered || cancellationToken.IsCancellationRequested)
                await RecordAsync(connection, request, completion, context);
        }
    }

    /// <inheritdoc/>
    public async Task<AiEmbeddingResult> EmbedAsync(AiConnection connection, AiEmbeddingRequest request, AiCallContext context, CancellationToken cancellationToken = default)
    {
        var config = await PrepareAsync(connection, context, cancellationToken);
        AiEmbeddingResult result = null;

        try
        {
            result = await client.EmbedAsync(config, request, cancellationToken);

            return result;
        }
        finally
        {
            if (result != null || cancellationToken.IsCancellationRequested)
            {
                // Embedding models charge for input only; without a count, about four characters a token.
                var tokens = result?.InputTokens ?? request.Inputs.Sum(i => (long)(i?.Length ?? 0)) / 4 + 1;
                var usage = Usage(connection, new AiCompletionRequest { Model = request.Model }, new AiCompletion { Model = result?.Model ?? request.Model, InputTokens = tokens, OutputTokens = 0 }, context);

                if (result?.InputTokens == null)
                {
                    usage.EstimatedCost = usage.Cost;
                    usage.Cost = null;
                    usage.InputTokens = null;
                }

                try
                {
                    await usageRecorder.RecordAsync(usage, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.Error(ex, "Usage of an embedding call through connection {Connection} could not be stored", connection.Name);
                }
            }
        }
    }

    private async Task<AiProviderConfig> PrepareAsync(AiConnection connection, AiCallContext context, CancellationToken cancellationToken)
    {
        if (!connection.IsEnabled && !context.AllowDisabled)
            throw new AiConnectionException($"The AI connection '{connection.Name}' is disabled.");

        await budgetGuard.EnsureAllowedAsync(connection.ProjectId, context.WorkflowId, connection.HasPrices(), cancellationToken);

        var config = connection.ToProviderConfig(await ResolveKeyAsync(connection, cancellationToken));

        config.TimeoutSeconds = context.TimeoutSeconds;

        return config;
    }

    private async Task RecordAsync(AiConnection connection, AiCompletionRequest request, AiCompletion completion, AiCallContext context)
    {
        try
        {
            // The call is paid for: a caller that goes away now must not stop it from being counted.
            await usageRecorder.RecordAsync(ToUsage(connection, request, completion, context), CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Usage of an AI call through connection {Connection} could not be stored", connection.Name);
        }
    }

    /// <summary>
    /// The usage of a call. Without token counts the cost is unknown, and an estimate on the high side counts for budgets:
    /// every output token allowed when the answer was broken off, about three characters a token otherwise.
    /// </summary>
    internal static AiUsage ToUsage(AiConnection connection, AiCompletionRequest request, AiCompletion completion, AiCallContext context)
    {
        var usage = Usage(connection, request, completion ?? new AiCompletion(), context);

        if (completion?.InputTokens is { } && completion.OutputTokens is { } && AiUsageRecorder.Sanitize(usage).Cost != null)
            return usage;

        var sent = (request.SystemPrompt?.Length ?? 0)
                   + (request.Prompt?.Length ?? 0)
                   + (request.Messages ?? []).Sum(m => (m.Text?.Length ?? 0) + m.ToolCalls.Sum(c => c.Arguments?.Length ?? 0) + m.ToolResults.Sum(r => r.Content?.Length ?? 0) + (m.ProviderContent?.Json.Length ?? 0))
                   + request.Tools.Sum(t => t.Description?.Length + t.InputSchema?.Length ?? 0);

        var written = completion == null ? request.MaxTokens : ((completion.Text?.Length ?? 0) + completion.ToolCalls.Sum(c => c.Arguments?.Length ?? 0) + (completion.ProviderContent?.Json.Length ?? 0)) / 3 + 1;

        usage.EstimatedCost = AiCost.Calculate(AiCost.Plausible(completion?.InputTokens) ?? sent / 3 + 1, AiCost.Plausible(completion?.OutputTokens) ?? Math.Max(written, 1), connection.InputPricePerMillion, connection.OutputPricePerMillion);

        return usage;
    }

    private static AiUsage Usage(AiConnection connection, AiCompletionRequest request, AiCompletion completion, AiCallContext context)
    {
        var (cacheRead, cacheWrite) = AiCost.CachePrices(connection.Provider, connection.InputPricePerMillion, connection.CachedInputPricePerMillion, connection.CacheWritePricePerMillion);

        return new()
        {
            Id = Guid.CreateVersion7(),
            ProjectId = connection.ProjectId,
            CreatedAt = DateTime.UtcNow,
            Source = context.Source,
            Operation = context.Operation,
            ConnectionId = connection.Id,
            ConnectionName = connection.Name,
            Provider = connection.Provider.ToString(),
            Model = AiUsageRecorder.Limit(completion.Model ?? request.Model ?? connection.DefaultModel, 200),
            InputTokens = completion.InputTokens,
            OutputTokens = completion.OutputTokens,
            CacheReadTokens = AiCost.Plausible(completion.CacheReadTokens),
            CacheWriteTokens = AiCost.Plausible(completion.CacheWriteTokens),
            InputPricePerMillion = connection.InputPricePerMillion,
            OutputPricePerMillion = connection.OutputPricePerMillion,
            CacheReadPricePerMillion = cacheRead,
            CacheWritePricePerMillion = cacheWrite,
            Cost = AiCost.Calculate(completion.InputTokens, completion.OutputTokens, connection.InputPricePerMillion, connection.OutputPricePerMillion, completion.CacheReadTokens, completion.CacheWriteTokens, cacheRead, cacheWrite),
            OccurrenceId = context.OccurrenceId,
            WorkflowId = context.WorkflowId,
            WorkflowRunId = context.WorkflowRunId,
            WorkflowStepId = context.WorkflowStepId,
            UserName = AiUsageRecorder.Limit(context.UserName, 100)
        };
    }

    /// <summary>The cost of a call with the connection's prices, its cache prices included.</summary>
    internal static decimal? Cost(AiConnection connection, AiCompletion completion)
    {
        var (read, write) = AiCost.CachePrices(connection.Provider, connection.InputPricePerMillion, connection.CachedInputPricePerMillion, connection.CacheWritePricePerMillion);

        return AiCost.Calculate(completion.InputTokens, completion.OutputTokens, connection.InputPricePerMillion, connection.OutputPricePerMillion, completion.CacheReadTokens, completion.CacheWriteTokens, read, write);
    }

    private async Task<string> ResolveKeyAsync(AiConnection connection, CancellationToken cancellationToken)
    {
        if (connection.KeyReference() is not { } reference)
            return null;

        // Resolved values are JSON-escaped, so the reference is resolved as a JSON string and read back.
        var resolved = JsonSerializer.Deserialize<string>(await secretResolver.ResolveAsync($"\"{reference}\"", connection.ProjectId, cancellationToken));

        return resolved == reference ? throw new AiConnectionException("Secret references are disabled on this server, so the key cannot be read.") : resolved;
    }
}
