using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Milvaion.Operator.Reconciliation;

namespace Milvaion.Operator.Appliers;

/// <summary>
/// Calls the Milvaion REST API with the api key and unwraps its response envelope
/// (<c>{isSuccess, statusCode, messages, data}</c>).
/// </summary>
public class MilvaionApiClient(HttpClient http, IOptions<OperatorOptions> options)
{
    private readonly OperatorOptions _options = options.Value;

    /// <summary>
    /// Sends a request to <c>/api/v1{path}</c> and returns the envelope's data. Throws <see cref="ApplyException"/>
    /// when the API refuses it.
    /// </summary>
    public virtual async Task<JsonNode> SendAsync(HttpMethod method, string path, object body, CancellationToken cancellationToken)
    {
        var url = $"{_options.MilvaionUrl?.TrimEnd('/')}/api/v1{path}";

        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-ApiKey", _options.ApiKey);
        request.Headers.UserAgent.ParseAdd("milvaion-operator");

        if (!string.IsNullOrWhiteSpace(_options.Project))
            request.Headers.Add("X-Milvaion-Project", _options.Project);

        if (body is not null)
            request.Content = JsonContent.Create(body, body.GetType(), options: MilvaionJson.Options);

        HttpResponseMessage response;

        try
        {
            response = await http.SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            throw new ApplyException($"Cannot reach Milvaion at {_options.MilvaionUrl}: {ex.Message}", ex);
        }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);

            if (response.StatusCode == HttpStatusCode.Unauthorized)
                throw new ApplyException("Milvaion refused the api key (401): it is missing, invalid, expired or revoked.");

            JsonObject envelope = null;

            try
            {
                envelope = JsonNode.Parse(text) as JsonObject;
            }
            catch (JsonException)
            {
            }

            var messages = envelope?["messages"] is JsonArray m
                ? string.Join("; ", m.Select(x => x?["message"]?.GetValue<string>()).Where(x => !string.IsNullOrWhiteSpace(x)))
                : null;

            if (response.StatusCode == HttpStatusCode.Forbidden)
                throw new ApplyException($"Milvaion refused the request (403): {(string.IsNullOrEmpty(messages) ? "the api key lacks a permission it needs" : messages)}");

            if (!response.IsSuccessStatusCode || envelope is null || envelope["isSuccess"]?.GetValue<bool>() != true)
            {
                var reason = !string.IsNullOrEmpty(messages) ? messages : Shorten(text);

                throw new ApplyException($"Milvaion returned HTTP {(int)response.StatusCode}: {reason}");
            }

            return envelope["data"];
        }
    }

    private static string Shorten(string text) => string.IsNullOrWhiteSpace(text) ? "no details" : text.Length <= 300 ? text.Trim() : text[..300] + "...";
}

/// <summary>
/// JSON settings of the API: camelCase.
/// </summary>
public static class MilvaionJson
{
    /// <summary>Options.</summary>
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web);
}
