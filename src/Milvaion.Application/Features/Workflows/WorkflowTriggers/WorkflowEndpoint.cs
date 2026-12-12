using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Features.Workflows.WorkflowTriggers;

/// <summary>
/// Settings of an endpoint trigger: a workflow served as an HTTP endpoint of its project, at
/// <c>/api/v1/endpoints/{project}/{path}</c>. Stored as JSON in <see cref="WorkflowTrigger.Config"/>. When the trigger has a
/// secret, callers send its value as a bearer token.
/// </summary>
public sealed partial class WorkflowEndpoint
{
    /// <summary>Path the endpoints are served under, followed by the slug of the project and the path of the endpoint.</summary>
    public const string BasePath = "/api/v1/endpoints";

    /// <summary>Longest a request waits for the run when no timeout is set, in seconds.</summary>
    public const int DefaultTimeoutSeconds = 30;

    /// <summary>The methods an endpoint may answer.</summary>
    public static readonly string[] Methods = ["GET", "POST", "PUT", "PATCH", "DELETE"];

    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>HTTP method.</summary>
    public string Method { get; set; } = "POST";

    /// <summary>Path under the project, such as <c>orders/{id}</c>. A segment in braces is a parameter of the input.</summary>
    public string Path { get; set; }

    /// <summary>Short text for the OpenAPI document.</summary>
    public string Summary { get; set; }

    /// <summary>Field of the result that is sent as the body; the whole result when empty.</summary>
    public string ResponseField { get; set; }

    /// <summary>The segments of the path; parameters keep their braces.</summary>
    [JsonIgnore]
    public string[] Segments => Path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The path with parameter names left out, to find two endpoints that answer the same requests.</summary>
    [JsonIgnore]
    public string Shape => $"{Method} " + string.Join('/', Segments.Select(s => s.StartsWith('{') ? "{}" : s.ToLowerInvariant()));

    /// <summary>Reads and checks the settings.</summary>
    public static WorkflowEndpoint Parse(JsonNode json, out List<string> errors)
    {
        errors = [];

        WorkflowEndpoint endpoint;

        try
        {
            endpoint = json?.Deserialize<WorkflowEndpoint>(_jsonOptions) ?? new WorkflowEndpoint();
        }
        catch (JsonException ex)
        {
            errors.Add($"The settings cannot be read: {ex.Message}");
            return null;
        }

        endpoint.Method = endpoint.Method?.Trim().ToUpperInvariant();
        endpoint.Path = endpoint.Path?.Trim().Trim('/');
        endpoint.Summary = string.IsNullOrWhiteSpace(endpoint.Summary) ? null : endpoint.Summary.Trim();
        endpoint.ResponseField = string.IsNullOrWhiteSpace(endpoint.ResponseField) ? null : endpoint.ResponseField.Trim();

        if (!Methods.Contains(endpoint.Method))
            errors.Add($"method: Use {string.Join(", ", Methods)}.");

        if (string.IsNullOrEmpty(endpoint.Path) || endpoint.Path.Length > 200)
        {
            errors.Add("path: Give the path, such as orders/{id}, at most 200 characters.");
        }
        else
        {
            var segments = endpoint.Segments;

            if (segments.Length > 10 || segments.Any(s => !SegmentRegex().IsMatch(s)))
                errors.Add("path: Use at most 10 segments of letters, digits, '-', '_' and '.', or a parameter in braces such as {id}.");
            else if (segments.Where(s => s.StartsWith('{')).GroupBy(s => s).Any(g => g.Count() > 1))
                errors.Add("path: A parameter may appear once.");
            else if (segments[0].StartsWith('{'))
                errors.Add("path: Start with a fixed segment, such as orders/{id}.");
        }

        if (endpoint.Summary?.Length > 200)
            errors.Add("summary: At most 200 characters.");

        if (endpoint.ResponseField != null && !FieldRegex().IsMatch(endpoint.ResponseField))
            errors.Add("responseField: Use 1 to 64 letters, digits, '_' and '-'.");

        return errors.Count == 0 ? endpoint : null;
    }

    /// <summary>Reads stored settings.</summary>
    public static WorkflowEndpoint Read(string json) => string.IsNullOrWhiteSpace(json) ? null : JsonSerializer.Deserialize<WorkflowEndpoint>(json, _jsonOptions);

    /// <summary>The settings as stored.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, _jsonOptions);

    /// <summary>
    /// Whether the endpoint answers the request, and the values of its parameters.
    /// </summary>
    public bool TryMatch(string method, string[] segments, out Dictionary<string, string> parameters)
    {
        parameters = null;

        if (!string.Equals(method, Method, StringComparison.OrdinalIgnoreCase))
            return false;

        var own = Segments;

        if (own.Length != segments.Length)
            return false;

        var values = new Dictionary<string, string>(StringComparer.Ordinal);

        for (var i = 0; i < own.Length; i++)
        {
            if (own[i].StartsWith('{'))
                values[own[i][1..^1]] = Uri.UnescapeDataString(segments[i]);
            else if (!string.Equals(own[i], segments[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }

        parameters = values;

        return true;
    }

    /// <summary>
    /// The body of the response: the field chosen of the only result, the only result, or the results by step key.
    /// </summary>
    public JsonNode ReadResponse(JsonObject results)
    {
        var node = results.Count == 1 ? results.First().Value : results;

        if (ResponseField != null && node is JsonObject obj && obj.ContainsKey(ResponseField))
            return obj[ResponseField];

        return node;
    }

    [GeneratedRegex(@"^([A-Za-z0-9._-]{1,64}|\{[A-Za-z_][A-Za-z0-9_]{0,63}\})$")]
    private static partial Regex SegmentRegex();

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex FieldRegex();
}
