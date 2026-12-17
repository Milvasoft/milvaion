using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Fulow.Ai;

/// <summary>
/// Google Gemini through the Generative Language REST API (generateContent).
/// </summary>
public class GeminiAiProvider(IHttpClientFactory httpClientFactory) : IAiProvider
{
    /// <summary>
    /// Named HttpClient used for Gemini calls.
    /// </summary>
    public const string HttpClientName = AiServiceCollectionExtensions.HttpClientName;

    private const string _defaultBaseUrl = "https://generativelanguage.googleapis.com";

    private readonly IHttpClientFactory _httpClientFactory = httpClientFactory;

    public AiProviderType Type => AiProviderType.Gemini;

    public async Task<AiCompletion> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken)
    {
        using var message = BuildMessage(request, "generateContent");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(request.Config.TimeoutSeconds));

        string responseText;

        try
        {
            using var response = await SendAsync(message, AiServiceCollectionExtensions.HttpClientFor(request.Config), timeout.Token);

            responseText = await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch (Exception ex) when (MapError(ex, request, cancellationToken) is { } mapped)
        {
            throw mapped;
        }

        var json = JsonNode.Parse(responseText);

        var parts = new JsonArray([.. ReadParts(json).Select(part => part.DeepClone())]);

        return new AiCompletion
        {
            Text = ReadText(json),
            ToolCalls = ReadToolCalls(parts),
            ProviderContent = new AiProviderContent(AiProviderType.Gemini, parts.ToJsonString()),
            Model = json?["modelVersion"]?.GetValue<string>() ?? ModelName(request),
            StopReason = NormalizeFinishReason(ReadFinishReason(json), parts),
            InputTokens = json?["usageMetadata"]?["promptTokenCount"]?.GetValue<long>(),
            OutputTokens = json?["usageMetadata"]?["candidatesTokenCount"]?.GetValue<long>(),
            // Gemini caches the start of a request by itself; the prompt count already includes the cached part.
            CacheReadTokens = json?["usageMetadata"]?["cachedContentTokenCount"]?.GetValue<long>(),
        };
    }

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiCompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        var parts = new JsonArray();
        string model = null, finishReason = null;
        long? inputTokens = null, outputTokens = null, cachedTokens = null;

        await foreach (var json in ReadEventsAsync(request, cancellationToken).MapErrors(ex => MapError(ex, request, cancellationToken), cancellationToken))
        {
            var delta = ReadText(json);

            foreach (var part in ReadParts(json))
                parts.Add(part.DeepClone());

            finishReason = ReadFinishReason(json) ?? finishReason;
            model = json?["modelVersion"]?.GetValue<string>() ?? model;
            // Running totals, repeated in every event.
            inputTokens = json?["usageMetadata"]?["promptTokenCount"]?.GetValue<long>() ?? inputTokens;
            outputTokens = json?["usageMetadata"]?["candidatesTokenCount"]?.GetValue<long>() ?? outputTokens;
            cachedTokens = json?["usageMetadata"]?["cachedContentTokenCount"]?.GetValue<long>() ?? cachedTokens;

            if (string.IsNullOrEmpty(delta))
                continue;

            text.Append(delta);

            yield return new AiStreamEvent { Text = delta };
        }

        yield return new AiStreamEvent
        {
            Completion = new AiCompletion
            {
                Text = text.ToString(),
                ToolCalls = ReadToolCalls(parts),
                ProviderContent = new AiProviderContent(AiProviderType.Gemini, parts.ToJsonString()),
                Model = model ?? ModelName(request),
                StopReason = NormalizeFinishReason(finishReason, parts),
                InputTokens = inputTokens,
                OutputTokens = outputTokens,
                CacheReadTokens = cachedTokens,
            }
        };
    }

    private async IAsyncEnumerable<JsonNode> ReadEventsAsync(AiCompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var message = BuildMessage(request, "streamGenerateContent?alt=sse");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(request.Config.TimeoutSeconds));

        using var response = await SendAsync(message, AiServiceCollectionExtensions.HttpClientFor(request.Config), timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));

        while (await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.StartsWith("data:", StringComparison.Ordinal))
                yield return JsonNode.Parse(line["data:".Length..]);
        }
    }

    public async Task<AiEmbeddingResult> EmbedAsync(AiEmbeddingRequest request, CancellationToken cancellationToken)
    {
        var model = request.Model.StartsWith("models/", StringComparison.Ordinal) ? request.Model["models/".Length..] : request.Model;
        var baseUrl = string.IsNullOrWhiteSpace(request.Config.BaseUrl) ? _defaultBaseUrl : request.Config.BaseUrl.TrimEnd('/');

        var body = new JsonObject
        {
            ["requests"] = new JsonArray([.. request.Inputs.Select(text =>
            {
                var item = new JsonObject
                {
                    ["model"] = $"models/{model}",
                    ["content"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = text }) }
                };

                if (request.Dimensions is { } dimensions)
                    item["outputDimensionality"] = dimensions;

                return (JsonNode)item;
            })])
        };

        using var message = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/v1beta/models/{Uri.EscapeDataString(model)}:batchEmbedContents") { Content = JsonContent.Create(body) };

        message.Headers.Add("x-goog-api-key", request.ApiKey);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(request.Config.TimeoutSeconds));

        string responseText;

        try
        {
            using var response = await SendAsync(message, AiServiceCollectionExtensions.HttpClientFor(request.Config), timeout.Token);

            responseText = await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AiProviderException($"Gemini did not answer within {request.Config.TimeoutSeconds} seconds.", true, ex);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new AiProviderException($"Could not reach the Gemini API: {ex.Message}", true, ex);
        }

        var vectors = (JsonNode.Parse(responseText)?["embeddings"]?.AsArray() ?? [])
                      .Select(e => (e?["values"]?.AsArray() ?? []).Select(v => v.GetValue<float>()).ToArray())
                      .ToList();

        if (vectors.Count != request.Inputs.Count)
            throw new AiProviderException("The embedding API returned fewer vectors than texts.", true);

        return new AiEmbeddingResult { Vectors = vectors, Model = model };
    }

    private static HttpRequestMessage BuildMessage(AiCompletionRequest request, string method)
    {
        if (string.IsNullOrWhiteSpace(request.Model))
            throw new AiProviderException("No model given: set Model in the job data or DefaultModel in the provider configuration.", false);

        var generationConfig = new JsonObject { ["maxOutputTokens"] = request.MaxTokens };

        if (request.Temperature is { } temperature)
            generationConfig["temperature"] = temperature;

        if (request.JsonOutput)
            generationConfig["responseMimeType"] = "application/json";

        var body = new JsonObject
        {
            ["contents"] = new JsonArray([.. request.Conversation().Select(ToContent)]),
            ["generationConfig"] = generationConfig
        };

        if (request.Tools.Count > 0)
        {
            body["tools"] = new JsonArray(new JsonObject
            {
                ["functionDeclarations"] = new JsonArray([.. request.Tools.Select(t => (JsonNode)new JsonObject { ["name"] = t.Name, ["description"] = t.Description, ["parametersJsonSchema"] = JsonNode.Parse(t.InputSchema) })])
            });
        }

        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
            body["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = request.SystemPrompt }) };

        var baseUrl = string.IsNullOrWhiteSpace(request.Config.BaseUrl) ? _defaultBaseUrl : request.Config.BaseUrl.TrimEnd('/');

        var message = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/v1beta/models/{Uri.EscapeDataString(ModelName(request))}:{method}")
        {
            Content = JsonContent.Create(body)
        };

        // Header, not the ?key= query parameter, so the key does not end up in URL logs.
        message.Headers.Add("x-goog-api-key", request.ApiKey);

        return message;
    }

    /// <summary>
    /// Sends the request and returns a successful response, or throws the API's error.
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, string client, CancellationToken cancellationToken)
    {
        var response = await _httpClientFactory.CreateClient(client).SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

        if (response.IsSuccessStatusCode)
            return response;

        using (response)
        {
            var responseText = await response.Content.ReadAsStringAsync(cancellationToken);
            var status = (int)response.StatusCode;
            var error = TryReadError(responseText) ?? Truncate(responseText);

            throw new AiProviderException($"Gemini API returned {status}: {error}", AiPromptHelper.IsTransientStatus(status));
        }
    }

    private static AiProviderException MapError(Exception exception, AiCompletionRequest request, CancellationToken cancellationToken) => exception switch
    {
        OperationCanceledException when !cancellationToken.IsCancellationRequested => new AiProviderException($"Gemini did not answer within {request.Config.TimeoutSeconds} seconds.", true, exception),
        HttpRequestException or IOException => new AiProviderException($"Could not reach the Gemini API: {exception.Message}", true, exception),
        _ => null
    };

    private static string ModelName(AiCompletionRequest request) => request.Model.StartsWith("models/", StringComparison.Ordinal) ? request.Model["models/".Length..] : request.Model;

    /// <summary>
    /// The finish reason of the first candidate. Throws when the prompt or the answer was blocked.
    /// </summary>
    private static string ReadFinishReason(JsonNode json)
    {
        if (json?["promptFeedback"]?["blockReason"]?.GetValue<string>() is { } blockReason)
            throw new AiProviderException($"Gemini blocked the prompt: {blockReason}.", false);

        var finishReason = FirstCandidate(json)?["finishReason"]?.GetValue<string>();

        if (finishReason is "SAFETY" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "SPII" or "RECITATION")
            throw new AiProviderException($"Gemini stopped the answer: {finishReason}.", false);

        return finishReason;
    }

    private static JsonNode ToContent(AiMessage message)
    {
        if (message.Role == AiMessageRole.User)
            return Content("user", [.. message.Attachments.Select(a => (JsonNode)new JsonObject { ["inlineData"] = new JsonObject { ["mimeType"] = a.MediaType.ToLowerInvariant(), ["data"] = Convert.ToBase64String(a.Data) } }),
                                    new JsonObject { ["text"] = message.Text ?? string.Empty }]);

        if (message.Role == AiMessageRole.Tool)
            return Content("user", [.. message.ToolResults.Select(r => new JsonObject
            {
                ["functionResponse"] = new JsonObject { ["name"] = r.Name, ["response"] = new JsonObject { [r.IsError ? "error" : "output"] = r.Content } }
            })]);

        // Sent back as it came: parts can carry signatures.
        if (message.ProviderContent?.Provider == AiProviderType.Gemini && JsonNode.Parse(message.ProviderContent.Json) is JsonArray { Count: > 0 } parts)
            return new JsonObject { ["role"] = "model", ["parts"] = parts };

        List<JsonNode> built = [];

        if (!string.IsNullOrEmpty(message.Text))
            built.Add(new JsonObject { ["text"] = message.Text });

        built.AddRange(message.ToolCalls.Select(c => new JsonObject { ["functionCall"] = new JsonObject { ["name"] = c.Name, ["args"] = AiPromptHelper.ParseJsonAnswer(c.Arguments) ?? new JsonObject() } }));

        return Content("model", [.. built]);
    }

    private static JsonObject Content(string role, params JsonNode[] parts) => new() { ["role"] = role, ["parts"] = new JsonArray(parts) };

    private static IEnumerable<JsonNode> ReadParts(JsonNode json) => (FirstCandidate(json)?["content"]?["parts"]?.AsArray() ?? []).Where(p => p != null);

    private static string ReadText(JsonNode json) => string.Concat(ReadParts(json).Where(p => p["thought"]?.GetValue<bool>() != true).Select(p => p["text"]?.GetValue<string>()));

    /// <summary>
    /// The function calls among the parts. The API may leave out ids, so a call is known by its place.
    /// </summary>
    private static List<AiToolCall> ReadToolCalls(JsonArray parts)
        => [.. parts.Select(p => p["functionCall"]).Where(c => c != null).Select((c, i) => new AiToolCall(c["id"]?.GetValue<string>() ?? $"call_{i}", c["name"]?.GetValue<string>(), c["args"]?.ToJsonString() ?? "{}"))];

    private static JsonNode FirstCandidate(JsonNode json) => json?["candidates"] is JsonArray { Count: > 0 } candidates ? candidates[0] : null;

    private static string NormalizeFinishReason(string finishReason, JsonArray parts) => finishReason switch
    {
        "STOP" => parts.Any(p => p["functionCall"] != null) ? "tool_use" : "end",
        "MAX_TOKENS" => "max_tokens",
        null => null,
        var other => other.ToLowerInvariant()
    };

    private static string TryReadError(string responseText)
    {
        try
        {
            return JsonNode.Parse(responseText)?["error"]?["message"]?.GetValue<string>();
        }
        catch
        {
            return null;
        }
    }

    private static string Truncate(string text) => text?.Length > 500 ? text[..500] + "..." : text;
}
