using AiWorker.Options;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace AiWorker.Services;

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
        var model = request.Model.StartsWith("models/", StringComparison.Ordinal) ? request.Model["models/".Length..] : request.Model;

        using var message = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/v1beta/models/{Uri.EscapeDataString(model)}:generateContent")
        {
            Content = JsonContent.Create(body)
        };

        // Header, not the ?key= query parameter, so the key does not end up in URL logs.
        message.Headers.Add("x-goog-api-key", request.ApiKey);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(request.Config.TimeoutSeconds));

        HttpResponseMessage response;
        string responseText;

        try
        {
            response = await _httpClientFactory.CreateClient(HttpClientName).SendAsync(message, timeout.Token);
            responseText = await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new AiProviderException($"Gemini did not answer within {request.Config.TimeoutSeconds} seconds.", true, ex);
        }
        catch (HttpRequestException ex)
        {
            throw new AiProviderException($"Could not reach the Gemini API: {ex.Message}", true, ex);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                var error = TryReadError(responseText) ?? Truncate(responseText);

                throw new AiProviderException($"Gemini API returned {status}: {error}", AiPromptHelper.IsTransientStatus(status));
            }
        }

        var json = JsonNode.Parse(responseText);

        if (json?["promptFeedback"]?["blockReason"]?.GetValue<string>() is { } blockReason)
            throw new AiProviderException($"Gemini blocked the prompt: {blockReason}.", false);

        var candidate = json?["candidates"]?[0];
        var finishReason = candidate?["finishReason"]?.GetValue<string>();

        if (finishReason is "SAFETY" or "PROHIBITED_CONTENT" or "BLOCKLIST" or "SPII" or "RECITATION")
            throw new AiProviderException($"Gemini stopped the answer: {finishReason}.", false);

        var text = string.Concat((candidate?["content"]?["parts"]?.AsArray() ?? [])
                                     .Where(p => p?["thought"]?.GetValue<bool>() != true)
                                     .Select(p => p?["text"]?.GetValue<string>()));

        var usage = json?["usageMetadata"];

        return new AiCompletion
        {
            Text = text,
            Model = json?["modelVersion"]?.GetValue<string>() ?? model,
            StopReason = finishReason switch
            {
                "STOP" => "end",
                "MAX_TOKENS" => "max_tokens",
                null => null,
                var other => other.ToLowerInvariant()
            },
            InputTokens = usage?["promptTokenCount"]?.GetValue<long>(),
            OutputTokens = usage?["candidatesTokenCount"]?.GetValue<long>(),
        };
    }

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
