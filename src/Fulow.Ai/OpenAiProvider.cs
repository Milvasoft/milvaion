using OpenAI;
using OpenAI.Chat;
using System.ClientModel;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;

namespace Fulow.Ai;

/// <summary>
/// OpenAI (ChatGPT) through the official OpenAI SDK. With BaseUrl set it also serves any OpenAI-compatible API.
/// </summary>
public class OpenAiProvider(IHttpClientFactory httpClientFactory) : IAiProvider
{
    private readonly ConcurrentDictionary<(string ApiKey, string BaseUrl, int Timeout, string Http), OpenAIClient> _clients = new();

    public AiProviderType Type => AiProviderType.OpenAI;

    public async Task<AiCompletion> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken)
    {
        var (chatClient, messages, options) = Prepare(request);

        ChatCompletion completion;

        try
        {
            completion = (await chatClient.CompleteChatAsync(messages, options, cancellationToken)).Value;
        }
        catch (Exception ex) when (MapError(ex) is { } mapped)
        {
            throw mapped;
        }

        if (!string.IsNullOrEmpty(completion.Refusal))
            throw new AiProviderException($"The model declined the request: {completion.Refusal}", false);

        var text = string.Concat(completion.Content.Where(p => p.Kind == ChatMessageContentPartKind.Text).Select(p => p.Text));

        return new AiCompletion
        {
            Text = text,
            ToolCalls = [.. completion.ToolCalls.Select(c => new AiToolCall(c.Id, c.FunctionName, AiPromptHelper.EmptyObjectIfBlank(c.FunctionArguments?.ToString())))],
            Model = completion.Model,
            StopReason = NormalizeFinishReason(completion.FinishReason),
            InputTokens = completion.Usage?.InputTokenCount,
            OutputTokens = completion.Usage?.OutputTokenCount,
            // OpenAI caches the start of a request by itself; its input count already includes what came from the cache.
            CacheReadTokens = completion.Usage?.InputTokenDetails?.CachedTokenCount,
        };
    }

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiCompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var (chatClient, messages, options) = Prepare(request);

        var text = new StringBuilder();
        var refusal = new StringBuilder();
        var toolCalls = new SortedDictionary<int, (string Id, string Name, StringBuilder Arguments)>();
        string model = null, stopReason = null;
        long? inputTokens = null, outputTokens = null, cachedTokens = null;

        var updates = chatClient.CompleteChatStreamingAsync(messages, options, cancellationToken).MapErrors(MapError, cancellationToken);

        await foreach (var update in updates)
        {
            model = update.Model ?? model;
            refusal.Append(update.RefusalUpdate);

            if (update.FinishReason is { } finishReason)
                stopReason = NormalizeFinishReason(finishReason);

            if (update.Usage is { } usage)
                (inputTokens, outputTokens, cachedTokens) = (usage.InputTokenCount, usage.OutputTokenCount, usage.InputTokenDetails?.CachedTokenCount);

            foreach (var call in update.ToolCallUpdates)
            {
                if (!toolCalls.TryGetValue(call.Index, out var known))
                    known = (null, null, new StringBuilder());

                known.Arguments.Append(call.FunctionArgumentsUpdate?.ToString());
                toolCalls[call.Index] = (known.Id ?? call.ToolCallId, known.Name ?? call.FunctionName, known.Arguments);
            }

            foreach (var part in update.ContentUpdate)
            {
                if (part.Kind != ChatMessageContentPartKind.Text || string.IsNullOrEmpty(part.Text))
                    continue;

                text.Append(part.Text);

                yield return new AiStreamEvent { Text = part.Text };
            }
        }

        if (refusal.Length > 0)
            throw new AiProviderException($"The model declined the request: {refusal}", false);

        yield return new AiStreamEvent
        {
            Completion = new AiCompletion
            {
                Text = text.ToString(),
                ToolCalls = [.. toolCalls.Values.Select(c => new AiToolCall(c.Id, c.Name, AiPromptHelper.EmptyObjectIfBlank(c.Arguments.ToString())))],
                Model = model,
                StopReason = stopReason,
                InputTokens = inputTokens,
                OutputTokens = outputTokens,
                CacheReadTokens = cachedTokens,
            }
        };
    }

    public async Task<AiEmbeddingResult> EmbedAsync(AiEmbeddingRequest request, CancellationToken cancellationToken)
    {
        var openAiClient = BoundedClientCache.GetOrAdd(_clients, (request.ApiKey, request.Config.BaseUrl, request.Config.TimeoutSeconds, AiServiceCollectionExtensions.HttpClientFor(request.Config)), CreateClient);
        var client = openAiClient.GetEmbeddingClient(request.Model);
        var options = new OpenAI.Embeddings.EmbeddingGenerationOptions { Dimensions = request.Dimensions };

        OpenAI.Embeddings.OpenAIEmbeddingCollection result;

        try
        {
            result = (await client.GenerateEmbeddingsAsync(request.Inputs, options, cancellationToken)).Value;
        }
        catch (Exception ex) when (MapError(ex) is { } mapped)
        {
            throw mapped;
        }

        var vectors = new float[request.Inputs.Count][];

        foreach (var embedding in result)
        {
            if (embedding.Index >= 0 && embedding.Index < vectors.Length)
                vectors[embedding.Index] = embedding.ToFloats().ToArray();
        }

        if (vectors.Any(v => v == null))
            throw new AiProviderException("The embedding API returned fewer vectors than texts.", true);

        return new AiEmbeddingResult { Vectors = vectors, Model = result.Model, InputTokens = result.Usage?.InputTokenCount };
    }

    private (ChatClient Client, List<ChatMessage> Messages, ChatCompletionOptions Options) Prepare(AiCompletionRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Model))
            throw new AiProviderException("No model given: set Model in the job data or DefaultModel in the provider configuration.", false);

        var openAiClient = BoundedClientCache.GetOrAdd(_clients, (request.ApiKey, request.Config.BaseUrl, request.Config.TimeoutSeconds, AiServiceCollectionExtensions.HttpClientFor(request.Config)), CreateClient);

        List<ChatMessage> messages = [];

        var system = request.JsonOutput
            ? string.IsNullOrWhiteSpace(request.SystemPrompt) ? AiPromptHelper.JsonInstruction : $"{request.SystemPrompt}\n\n{AiPromptHelper.JsonInstruction}"
            : request.SystemPrompt;

        if (!string.IsNullOrWhiteSpace(system))
            messages.Add(new SystemChatMessage(system));

        foreach (var message in request.Conversation())
            messages.AddRange(ToMessages(message));

        var options = new ChatCompletionOptions
        {
            MaxOutputTokenCount = request.MaxTokens,
            Temperature = request.Temperature is { } t ? (float)t : null,
        };

        foreach (var tool in request.Tools)
            options.Tools.Add(ChatTool.CreateFunctionTool(tool.Name, tool.Description, BinaryData.FromString(tool.InputSchema)));

        if (request.JsonOutput)
            options.ResponseFormat = ChatResponseFormat.CreateJsonObjectFormat();

        if (ParseEffort(request.Effort) is { } effort)
            options.ReasoningEffortLevel = effort;

        return (openAiClient.GetChatClient(request.Model), messages, options);
    }

    private static IEnumerable<ChatMessage> ToMessages(AiMessage message)
    {
        if (message.Role == AiMessageRole.User)
        {
            if (message.Attachments.Count == 0)
                return [new UserChatMessage(message.Text)];

            List<ChatMessageContentPart> parts = [.. message.Attachments.Select(a => a.IsPdf
                ? ChatMessageContentPart.CreateFilePart(BinaryData.FromBytes(a.Data), a.MediaType, a.Name)
                : ChatMessageContentPart.CreateImagePart(BinaryData.FromBytes(a.Data), a.MediaType.ToLowerInvariant()))];

            parts.Add(ChatMessageContentPart.CreateTextPart(message.Text ?? string.Empty));

            return [new UserChatMessage(parts)];
        }

        if (message.Role == AiMessageRole.Tool)
            return message.ToolResults.Select(r => new ToolChatMessage(r.CallId, r.Content ?? string.Empty));

        if (message.ToolCalls.Count == 0)
            return [new AssistantChatMessage(message.Text ?? string.Empty)];

        var assistant = new AssistantChatMessage(message.ToolCalls.Select(c => ChatToolCall.CreateFunctionToolCall(c.Id, c.Name, BinaryData.FromString(AiPromptHelper.EmptyObjectIfBlank(c.Arguments)))));

        if (!string.IsNullOrEmpty(message.Text))
            assistant.Content.Add(ChatMessageContentPart.CreateTextPart(message.Text));

        return [assistant];
    }

    private static AiProviderException MapError(Exception exception) => exception switch
    {
        // The attempts of the SDK's retries; the last one says what went wrong.
        AggregateException { InnerExceptions.Count: > 0 } ex => MapError(ex.InnerExceptions[^1]) ?? new AiProviderException($"Could not reach the OpenAI API: {ex.InnerExceptions[^1].Message}", true, ex),
        ClientResultException ex => new AiProviderException($"OpenAI API returned {ex.Status}: {ex.Message}", ex.Status == 0 || AiPromptHelper.IsTransientStatus(ex.Status), ex),
        HttpRequestException ex => new AiProviderException($"Could not reach the OpenAI API: {ex.Message}", true, ex),
        _ => null
    };

    private static string NormalizeFinishReason(ChatFinishReason finishReason) => finishReason switch
    {
        ChatFinishReason.Stop => "end",
        ChatFinishReason.Length => "max_tokens",
        ChatFinishReason.ContentFilter => "refusal",
        ChatFinishReason.ToolCalls => "tool_use",
        var other => other.ToString()
    };

    private OpenAIClient CreateClient((string ApiKey, string BaseUrl, int Timeout, string Http) key)
    {
        var options = new OpenAIClientOptions
        {
            NetworkTimeout = TimeSpan.FromSeconds(key.Timeout),
            Transport = new System.ClientModel.Primitives.HttpClientPipelineTransport(httpClientFactory.CreateClient(key.Http))
        };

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
