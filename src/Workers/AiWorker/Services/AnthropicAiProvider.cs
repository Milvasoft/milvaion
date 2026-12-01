using AiWorker.Options;
using Anthropic;
using Anthropic.Exceptions;
using Anthropic.Models.Messages;
using System.Collections.Concurrent;

namespace AiWorker.Services;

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
        var client = _clients.GetOrAdd((request.ApiKey, request.Config.BaseUrl, request.Config.TimeoutSeconds), CreateClient);

        var system = request.JsonOutput
            ? string.IsNullOrWhiteSpace(request.SystemPrompt) ? AiPromptHelper.JsonInstruction : $"{request.SystemPrompt}\n\n{AiPromptHelper.JsonInstruction}"
            : request.SystemPrompt;

        var parameters = new MessageCreateParams
        {
            Model = request.Model ?? FallbackModel,
            MaxTokens = request.MaxTokens,
            System = string.IsNullOrWhiteSpace(system) ? null : system,
            Messages = [new UserMessageParam { Content = request.Prompt }],
            OutputConfig = ParseEffort(request.Effort) is { } effort ? new OutputConfig { Effort = effort } : null,
        };

        Message response;

        try
        {
            response = await client.Messages.Create(parameters, cancellationToken);
        }
        catch (AnthropicRateLimitException ex)
        {
            throw new AiProviderException($"Anthropic rate limit: {ex.Message}", true, ex);
        }
        catch (Anthropic4xxException ex)
        {
            // Bad request, wrong key, unknown model: the same request fails again.
            throw new AiProviderException($"Anthropic rejected the request: {ex.Message}", false, ex);
        }
        catch (AnthropicApiException ex)
        {
            throw new AiProviderException($"Anthropic API error: {ex.Message}", true, ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or AnthropicIOException)
        {
            throw new AiProviderException($"Could not reach the Anthropic API: {ex.Message}", true, ex);
        }

        var stopReason = response.StopReason?.Raw();

        if (stopReason == "refusal")
        {
            var details = response.StopDetails is { } d ? $" ({d.Category}: {d.Explanation})" : string.Empty;

            throw new AiProviderException($"Claude declined the request{details}.", false);
        }

        var text = string.Concat(response.Content.Select(b => b.Value).OfType<TextBlock>().Select(t => t.Text));

        return new AiCompletion
        {
            Text = text,
            Model = response.Model.Raw(),
            StopReason = stopReason == "end_turn" ? "end" : stopReason,
            InputTokens = response.Usage?.InputTokens,
            OutputTokens = response.Usage?.OutputTokens,
        };
    }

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
