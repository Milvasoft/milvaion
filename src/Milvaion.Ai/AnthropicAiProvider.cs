using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;

namespace Milvaion.Ai;

/// <summary>
/// Claude through the official Anthropic SDK (Messages API).
/// </summary>
public class AnthropicAiProvider : IAiProvider
{
    /// <summary>
    /// Model used when neither job data nor configuration names one.
    /// </summary>
    public const string FallbackModel = "claude-opus-5-5";

    private readonly ConcurrentDictionary<(string ApiKey, string BaseUrl, int Timeout), AnthropicClient> _clients = new();

    public AiProviderType Type => AiProviderType.Anthropic;

    public async Task<AiCompletion> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken)
    {
        Message response;

        try
        {
            response = await GetClient(request).Messages.Create(BuildParameters(request), cancellationToken);
        }
        catch (Exception ex) when (MapError(ex) is { } mapped)
        {
            throw mapped;
        }

        var stopReason = response.StopReason?.Raw();

        if (stopReason == "refusal")
            throw Refusal(response.StopDetails);

        var text = string.Concat(response.Content.Select(b => b.Value).OfType<TextBlock>().Select(t => t.Text));

        return new AiCompletion
        {
            Text = text,
            Model = response.Model.Raw(),
            StopReason = NormalizeStopReason(stopReason),
            InputTokens = response.Usage?.InputTokens,
            OutputTokens = response.Usage?.OutputTokens,
        };
    }

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiCompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        string model = null, stopReason = null;
        long? inputTokens = null, outputTokens = null;

        var events = GetClient(request).Messages.CreateStreaming(BuildParameters(request), cancellationToken).MapErrors(MapError, cancellationToken);

        await foreach (var streamEvent in events)
        {
            if (streamEvent.TryPickStart(out var start))
            {
                model = start.Message.Model.Raw();
                inputTokens = start.Message.Usage?.InputTokens;
            }
            else if (streamEvent.TryPickContentBlockDelta(out var block) && block.Delta.TryPickText(out var delta))
            {
                text.Append(delta.Text);

                yield return new AiStreamEvent { Text = delta.Text };
            }
            else if (streamEvent.TryPickDelta(out var messageDelta))
            {
                stopReason = messageDelta.Delta.StopReason?.Raw() ?? stopReason;
                outputTokens = messageDelta.Usage?.OutputTokens ?? outputTokens;

                if (stopReason == "refusal")
                    throw Refusal(messageDelta.Delta.StopDetails);
            }
        }

        yield return new AiStreamEvent
        {
            Completion = new AiCompletion
            {
                Text = text.ToString(),
                Model = model,
                StopReason = NormalizeStopReason(stopReason),
                InputTokens = inputTokens,
                OutputTokens = outputTokens,
            }
        };
    }

    private AnthropicClient GetClient(AiCompletionRequest request) => _clients.GetOrAdd((request.ApiKey, request.Config.BaseUrl, request.Config.TimeoutSeconds), CreateClient);

    private static MessageCreateParams BuildParameters(AiCompletionRequest request)
    {
        var system = request.JsonOutput
            ? string.IsNullOrWhiteSpace(request.SystemPrompt) ? AiPromptHelper.JsonInstruction : $"{request.SystemPrompt}\n\n{AiPromptHelper.JsonInstruction}"
            : request.SystemPrompt;

        return new MessageCreateParams
        {
            Model = request.Model ?? FallbackModel,
            MaxTokens = request.MaxTokens,
            System = string.IsNullOrWhiteSpace(system) ? null : system,
            Messages = [new UserMessageParam { Content = request.Prompt }],
            OutputConfig = ParseEffort(request.Effort) is { } effort ? new OutputConfig { Effort = effort } : null,
        };
    }

    private static AiProviderException MapError(Exception exception) => exception switch
    {
        AnthropicRateLimitException ex => new AiProviderException($"Anthropic rate limit: {ex.Message}", true, ex),
        // Bad request, wrong key, unknown model: the same request fails again.
        Anthropic4xxException ex => new AiProviderException($"Anthropic rejected the request: {ex.Message}", false, ex),
        AnthropicApiException ex => new AiProviderException($"Anthropic API error: {ex.Message}", true, ex),
        // An error event in the middle of a stream (usually overloaded).
        AnthropicSseException ex => new AiProviderException($"Anthropic API error: {ex.Message}", true, ex),
        HttpRequestException or AnthropicIOException => new AiProviderException($"Could not reach the Anthropic API: {exception.Message}", true, exception),
        _ => null
    };

    private static AiProviderException Refusal(RefusalStopDetails stopDetails)
    {
        var details = stopDetails is { } d ? $" ({d.Category}: {d.Explanation})" : string.Empty;

        return new AiProviderException($"Claude declined the request{details}.", false);
    }

    private static string NormalizeStopReason(string stopReason) => stopReason == "end_turn" ? "end" : stopReason;

    private static AnthropicClient CreateClient((string ApiKey, string BaseUrl, int Timeout) key) => string.IsNullOrWhiteSpace(key.BaseUrl)
        ? new AnthropicClient { ApiKey = key.ApiKey, Timeout = TimeSpan.FromSeconds(key.Timeout) }
        : new AnthropicClient { ApiKey = key.ApiKey, Timeout = TimeSpan.FromSeconds(key.Timeout), BaseUrl = key.BaseUrl };

    private static Effort? ParseEffort(string effort) => effort?.Trim().ToLowerInvariant() switch
    {
        "low" => Effort.Low,
        "medium" => Effort.Medium,
        "high" => Effort.High,
        "xhigh" => Effort.Xhigh,
        "max" => Effort.Max,
        _ => (Effort?)null
    };
}
