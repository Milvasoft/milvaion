using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Milvaion.Ai;

/// <summary>
/// Google Gemini through the Generative Language REST API (generateContent).
/// </summary>
public class GeminiAiProvider(IHttpClientFactory httpClientFactory) : IAiProvider
{
    /// <summary>
    /// Named HttpClient used for Gemini calls.
    /// </summary>
    public const string HttpClientName = "MilvaionAiWorkerGemini";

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
            using var response = await SendAsync(message, timeout.Token);

            responseText = await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch (Exception ex) when (MapError(ex, request, cancellationToken) is { } mapped)
        {
            throw mapped;
        }

        var json = JsonNode.Parse(responseText);

        return new AiCompletion
        {
            Text = ReadText(json),
            Model = json?["modelVersion"]?.GetValue<string>() ?? ModelName(request),
            StopReason = NormalizeFinishReason(ReadFinishReason(json)),
            InputTokens = json?["usageMetadata"]?["promptTokenCount"]?.GetValue<long>(),
            OutputTokens = json?["usageMetadata"]?["candidatesTokenCount"]?.GetValue<long>(),
        };
    }

    public async IAsyncEnumerable<AiStreamEvent> StreamAsync(AiCompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        string model = null, finishReason = null;
        long? inputTokens = null, outputTokens = null;

        await foreach (var json in ReadEventsAsync(request, cancellationToken).MapErrors(ex => MapError(ex, request, cancellationToken), cancellationToken))
        {
            var delta = ReadText(json);

            finishReason = ReadFinishReason(json) ?? finishReason;
            model = json?["modelVersion"]?.GetValue<string>() ?? model;
            // Running totals, repeated in every event.
            inputTokens = json?["usageMetadata"]?["promptTokenCount"]?.GetValue<long>() ?? inputTokens;
            outputTokens = json?["usageMetadata"]?["candidatesTokenCount"]?.GetValue<long>() ?? outputTokens;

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
                Model = model ?? ModelName(request),
                StopReason = NormalizeFinishReason(finishReason),
                InputTokens = inputTokens,
                OutputTokens = outputTokens,
            }
        };
    }

    private async IAsyncEnumerable<JsonNode> ReadEventsAsync(AiCompletionRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var message = BuildMessage(request, "streamGenerateContent?alt=sse");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        timeout.CancelAfter(TimeSpan.FromSeconds(request.Config.TimeoutSeconds));

        using var response = await SendAsync(message, timeout.Token);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(timeout.Token));

        while (await reader.ReadLineAsync(timeout.Token) is { } line)
        {
            if (line.StartsWith("data:", StringComparison.Ordinal))
                yield return JsonNode.Parse(line["data:".Length..]);
        }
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
            ["contents"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["parts"] = new JsonArray(new JsonObject { ["text"] = request.Prompt })
            }),
            ["generationConfig"] = generationConfig
        };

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
    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage message, CancellationToken cancellationToken)
    {
        var response = await _httpClientFactory.CreateClient(HttpClientName).SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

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

    private static string ReadText(JsonNode json) => string.Concat((FirstCandidate(json)?["content"]?["parts"]?.AsArray() ?? [])
                                                                       .Where(p => p?["thought"]?.GetValue<bool>() != true)
                                                                       .Select(p => p?["text"]?.GetValue<string>()));

    private static JsonNode FirstCandidate(JsonNode json) => json?["candidates"] is JsonArray { Count: > 0 } candidates ? candidates[0] : null;

    private static string NormalizeFinishReason(string finishReason) => finishReason switch
    {
        "STOP" => "end",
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
