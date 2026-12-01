using AiWorker.Options;
using OpenAI;
using OpenAI.Chat;
using System.ClientModel;
using System.Collections.Concurrent;

namespace AiWorker.Services;

/// <summary>
/// OpenAI (ChatGPT) through the official OpenAI SDK. With BaseUrl set it also serves any OpenAI-compatible API.
/// </summary>
public class OpenAiProvider : IAiProvider
{
    private readonly ConcurrentDictionary<(string ApiKey, string BaseUrl, int Timeout), OpenAIClient> _clients = new();

    public AiProviderType Type => AiProviderType.OpenAI;

    public async Task<AiCompletion> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Model))
            throw new AiProviderException("No model given: set Model in the job data or DefaultModel in the provider configuration.", false);

        var openAiClient = _clients.GetOrAdd((request.ApiKey, request.Config.BaseUrl, request.Config.TimeoutSeconds), CreateClient);
        var chatClient = openAiClient.GetChatClient(request.Model);

        List<ChatMessage> messages = [];

        var system = request.JsonOutput
            ? string.IsNullOrWhiteSpace(request.SystemPrompt) ? AiPromptHelper.JsonInstruction : $"{request.SystemPrompt}\n\n{AiPromptHelper.JsonInstruction}"
            : request.SystemPrompt;

        if (!string.IsNullOrWhiteSpace(system))
            messages.Add(new SystemChatMessage(system));

        messages.Add(new UserChatMessage(request.Prompt));

        var options = new ChatCompletionOptions
        {
            MaxOutputTokenCount = request.MaxTokens,
            Temperature = request.Temperature is { } t ? (float)t : null,
        };

        if (request.JsonOutput)
            options.ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat();

        if (ParseEffort(request.Effort) is { } effort)
            options.ReasoningEffortLevel = effort;

        ChatCompletion completion;

        try
        {
            completion = (await chatClient.CompleteChatAsync(messages, options, cancellationToken)).Value;
        }
        catch (ClientResultException ex)
        {
            throw new AiProviderException($"OpenAI API returned {ex.Status}: {ex.Message}", ex.Status == 0 || AiPromptHelper.IsTransientStatus(ex.Status), ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderException($"Could not reach the OpenAI API: {ex.Message}", true, ex);
        }

        if (!string.IsNullOrEmpty(completion.Refusal))
            throw new AiProviderException($"The model declined the request: {completion.Refusal}", false);

        var text = string.Concat(completion.Content.Where(p => p.Kind == ChatMessageContentPartKind.Text).Select(p => p.Text));

        return new AiCompletion
        {
            Text = text,
            Model = completion.Model,
            StopReason = completion.FinishReason switch
            {
                ChatFinishReason.Stop => "end",
                ChatFinishReason.Length => "max_tokens",
                ChatFinishReason.ContentFilter => "refusal",
                var other => other.ToString()
            },
            InputTokens = completion.Usage?.InputTokenCount,
            OutputTokens = completion.Usage?.OutputTokenCount,
        };
    }

    private static OpenAIClient CreateClient((string ApiKey, string BaseUrl, int Timeout) key)
    {
        var options = new OpenAIClientOptions { NetworkTimeout = TimeSpan.FromSeconds(key.Timeout) };

        if (!string.IsNullOrWhiteSpace(key.BaseUrl))
            options.Endpoint = new Uri(key.BaseUrl);

        // Local OpenAI-compatible servers (Ollama) need no key, but the SDK requires a non-empty one.
        return new OpenAIClient(new ApiKeyCredential(string.IsNullOrEmpty(key.ApiKey) ? "none" : key.ApiKey), options);
    }

    private static ChatReasoningEffortLevel? ParseEffort(string effort) => effort?.Trim().ToLowerInvariant() switch
    {
        "low" => ChatReasoningEffortLevel.Low,
        "medium" => ChatReasoningEffortLevel.Medium,
        "high" or "xhigh" or "max" => ChatReasoningEffortLevel.High,
        // Typed null: a bare null would go through the SDK's implicit string conversion and throw.
        _ => (ChatReasoningEffortLevel?)null
    };
}
