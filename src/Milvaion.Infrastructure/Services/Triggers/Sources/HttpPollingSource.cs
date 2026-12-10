using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Milvaion.Application.Interfaces;
using Microsoft.Extensions.Options;
using Milvaion.Application.Features.Workflows.WorkflowTriggers.Events;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Triggers.Sources;

/// <summary>
/// Sends the HTTP request of a polling trigger from the API. The client connects only to addresses that may be reached
/// (never link-local, private only when allowed) and follows no redirects; requests are not logged.
/// </summary>
public sealed class HttpPollingSource(IHttpClientFactory httpClientFactory, EventTriggerSecrets secrets, IOptions<EventTriggerOptions> options)
{
    /// <summary>
    /// Name of the HTTP client.
    /// </summary>
    public const string ClientName = "Milvaion.EventTriggers";

    private static readonly HashSet<string> _contentHeaders = new(StringComparer.OrdinalIgnoreCase) { "Content-Type", "Content-Language", "Content-Encoding", "Content-Disposition", "Content-MD5" };

    /// <summary>
    /// Sends the request.
    /// </summary>
    /// <returns>The event: <c>{ response: { status, headers, body } }</c>.</returns>
    /// <exception cref="EventTriggerException">The request failed or the answer is too large.</exception>
    public async Task<JsonObject> RequestAsync(WorkflowTrigger trigger, HttpProbeConfig http, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(new HttpMethod(http.Method), http.Url);

        var headers = new List<(string Name, string Value)>(http.Headers.Select(h => (h.Key, h.Value)));

        foreach (var (name, secret) in http.SecretHeaders)
            headers.Add((name, await secrets.GetAsync(trigger, secret, cancellationToken)));

        if (http.Body != null && http.Method is not ("GET" or "HEAD"))
            request.Content = new StringContent(http.Body, Encoding.UTF8, LooksLikeJson(http.Body) ? "application/json" : "text/plain");

        foreach (var (name, value) in headers)
        {
            if (_contentHeaders.Contains(name))
            {
                if (request.Content != null)
                {
                    request.Content.Headers.Remove(name);
                    request.Content.Headers.TryAddWithoutValidation(name, value);
                }
            }
            else
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(http.TimeoutSeconds));

        var client = httpClientFactory.CreateClient(ClientName);

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);

            var body = await ReadAsync(response.Content, options.Value.MaxResponseBytes, timeout.Token);

            return new JsonObject
            {
                ["response"] = new JsonObject
                {
                    ["status"] = (int)response.StatusCode,
                    ["headers"] = Headers(response.Headers, response.Content.Headers),
                    ["body"] = Parse(body, response.Content.Headers.ContentType),
                }
            };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new EventTriggerException($"The request was not answered within {http.TimeoutSeconds} seconds.");
        }
        catch (HttpRequestException ex)
        {
            throw new EventTriggerException($"The request failed: {ex.Message}");
        }
    }

    private static async Task<string> ReadAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream();

        var chunk = new byte[8192];
        int read;

        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > maxBytes)
                throw new EventTriggerException($"The answer is larger than {maxBytes} bytes.");

            buffer.Write(chunk, 0, read);
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static JsonObject Headers(HttpResponseHeaders headers, HttpContentHeaders contentHeaders)
    {
        var result = new JsonObject();

        foreach (var (name, values) in headers.Concat(contentHeaders))
        {
            // Cookies of the answer are not for expressions or the run's input.
            if (name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase))
                continue;

            result[name.ToLowerInvariant()] = string.Join(", ", values);
        }

        return result;
    }

    private static JsonNode Parse(string body, MediaTypeHeaderValue contentType)
    {
        if (string.IsNullOrEmpty(body))
            return null;

        if (contentType?.MediaType?.Contains("json", StringComparison.OrdinalIgnoreCase) == true || LooksLikeJson(body))
        {
            try
            {
                return JsonNode.Parse(body);
            }
            catch (JsonException)
            {
                // Text after all.
            }
        }

        return JsonValue.Create(body);
    }

    private static bool LooksLikeJson(string text)
    {
        var trimmed = text.AsSpan().TrimStart();

        return trimmed.Length > 0 && trimmed[0] is '{' or '[';
    }
}
