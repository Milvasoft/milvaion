using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Options;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvasoft.Milvaion.Sdk.Worker.KeyValue;

/// <summary>
/// A request to the key/value store failed.
/// </summary>
public class MilvaionKvException(string message, HttpStatusCode? statusCode = null, Exception inner = null) : Exception(message, inner)
{
    /// <summary>HTTP status of the answer, when there was one.</summary>
    public HttpStatusCode? StatusCode { get; } = statusCode;
}

/// <summary>
/// A write or delete with an expected version found the entry at another version.
/// </summary>
public sealed class KvVersionConflictException(string message, JobKvEntry current) : MilvaionKvException(message, HttpStatusCode.Conflict)
{
    /// <summary>The entry as it is now; null when there is none.</summary>
    public JobKvEntry Current { get; } = current;
}

/// <summary>
/// <c>context.Kv</c> of a worker that has no address or key of the API.
/// </summary>
internal sealed class UnavailableJobKv : IJobKv
{
    public static readonly UnavailableJobKv Instance = new();

    private static MilvaionKvException Error() => new("The key/value store needs the API: set Worker:Kv:ApiBaseUrl and Worker:Kv:ApiKey (or use the Http or Grpc transport).");

    public Task<T> GetAsync<T>(string key, string @namespace = null, CancellationToken cancellationToken = default) => throw Error();

    public Task<JobKvEntry> GetEntryAsync(string key, string @namespace = null, CancellationToken cancellationToken = default) => throw Error();

    public Task<JobKvEntry> SetAsync<T>(string key, T value, TimeSpan? ttl = null, long? expectedVersion = null, string @namespace = null, CancellationToken cancellationToken = default) => throw Error();

    public Task<decimal> IncrementAsync(string key, decimal by = 1, TimeSpan? ttl = null, string @namespace = null, CancellationToken cancellationToken = default) => throw Error();

    public Task<bool> DeleteAsync(string key, long? expectedVersion = null, string @namespace = null, CancellationToken cancellationToken = default) => throw Error();
}

/// <summary>
/// <see cref="IJobKv"/> over the API (<c>/api/v1/kv</c>), with the worker's API key.
/// </summary>
internal sealed class WorkerKvClient : IJobKv
{
    private static readonly ConcurrentDictionary<string, WorkerKvClient> _clients = new();
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _api;
    private readonly TimeSpan _timeout;

    private WorkerKvClient(string baseUrl, string apiKey, int timeoutSeconds, HttpMessageHandler handler)
    {
        _timeout = TimeSpan.FromSeconds(Math.Max(1, timeoutSeconds));

        // Redirects are refused: they would send the API key to another address.
        _api = new HttpClient(handler ?? new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5), AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(new Uri(baseUrl.TrimEnd('/') + "/"), "api/v1/kv/"),
            Timeout = Timeout.InfiniteTimeSpan,
        };

        _api.DefaultRequestHeaders.Add("X-ApiKey", apiKey);
    }

    /// <summary>The client of the worker; null when it has no address or key of the API.</summary>
    public static WorkerKvClient For(WorkerOptions options)
    {
        var settings = options?.Kv ?? new WorkerKvSettings();
        var (baseUrl, apiKey) = settings.Resolve(options);

        return baseUrl is null ? null : _clients.GetOrAdd($"{baseUrl}|{apiKey}", _ => new WorkerKvClient(baseUrl, apiKey, settings.RequestTimeoutSeconds, null));
    }

    internal static WorkerKvClient Create(string baseUrl, string apiKey, HttpMessageHandler handler) => new(baseUrl, apiKey, 30, handler);

    public async Task<T> GetAsync<T>(string key, string @namespace = null, CancellationToken cancellationToken = default)
    {
        var entry = await GetEntryAsync(key, @namespace, cancellationToken);

        return entry?.Value is null ? default : entry.Value.Deserialize<T>(_json);
    }

    public async Task<JobKvEntry> GetEntryAsync(string key, string @namespace = null, CancellationToken cancellationToken = default)
        => (await SendAsync(HttpMethod.Get, $"entry?{Query(key, @namespace)}", null, cancellationToken)).Entry;

    public async Task<JobKvEntry> SetAsync<T>(string key, T value, TimeSpan? ttl = null, long? expectedVersion = null, string @namespace = null, CancellationToken cancellationToken = default)
    {
        var body = new JsonObject
        {
            ["namespace"] = @namespace,
            ["key"] = key,
            ["value"] = JsonSerializer.SerializeToNode(value, _json),
            ["ttlSeconds"] = Seconds(ttl),
            ["expectedVersion"] = expectedVersion,
        };

        var (entry, found) = await SendAsync(HttpMethod.Put, "entry", body, cancellationToken);

        return found ? entry : throw new MilvaionKvException($"Key '{key}' could not be set.");
    }

    public async Task<decimal> IncrementAsync(string key, decimal by = 1, TimeSpan? ttl = null, string @namespace = null, CancellationToken cancellationToken = default)
    {
        var body = new JsonObject
        {
            ["namespace"] = @namespace,
            ["key"] = key,
            ["by"] = by,
            ["ttlSeconds"] = Seconds(ttl),
        };

        var (entry, _) = await SendAsync(HttpMethod.Post, "entry/increment", body, cancellationToken);

        return entry?.Value is JsonValue number && number.TryGetValue<decimal>(out var result)
            ? result
            : decimal.Parse(entry?.Value?.ToJsonString() ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    public async Task<bool> DeleteAsync(string key, long? expectedVersion = null, string @namespace = null, CancellationToken cancellationToken = default)
    {
        var query = Query(key, @namespace) + (expectedVersion is long version ? $"&expectedVersion={version.ToString(CultureInfo.InvariantCulture)}" : string.Empty);

        return (await SendAsync(HttpMethod.Delete, $"entry?{query}", null, cancellationToken)).Found;
    }

    private static long? Seconds(TimeSpan? ttl) => ttl is { } value ? (long)Math.Ceiling(value.TotalSeconds) : null;

    private static string Query(string key, string @namespace)
        => $"key={Uri.EscapeDataString(key ?? string.Empty)}" + (string.IsNullOrWhiteSpace(@namespace) ? string.Empty : $"&namespace={Uri.EscapeDataString(@namespace)}");

    // The API answers with its response wrapper: { isSuccess, messages: [{ message }], data }.
    private async Task<(JobKvEntry Entry, bool Found)> SendAsync(HttpMethod method, string path, JsonObject body, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);

        using var request = new HttpRequestMessage(method, path);

        if (body != null)
            request.Content = JsonContent.Create(body, options: _json);

        HttpResponseMessage response;

        try
        {
            response = await _api.SendAsync(request, timeout.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MilvaionKvException($"The API did not answer within {_timeout.TotalSeconds:0} seconds.", inner: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new MilvaionKvException($"The API could not be reached: {ex.Message}", inner: ex);
        }

        using (response)
        {
            JsonObject answer = null;

            try
            {
                answer = await response.Content.ReadFromJsonAsync<JsonObject>(_json, cancellationToken);
            }
            catch (Exception ex) when (ex is JsonException or NotSupportedException)
            {
                // Not an answer of the API (a proxy page): the status says enough.
            }

            if (answer == null)
                throw new MilvaionKvException($"The API answered {(int)response.StatusCode} {response.ReasonPhrase}.", response.StatusCode);

            var message = (answer["messages"] as JsonArray)?.Select(m => m?["message"]?.GetValue<string>()).FirstOrDefault(m => !string.IsNullOrEmpty(m));
            var entry = ToEntry(answer["data"] as JsonObject);

            if (answer["isSuccess"]?.GetValue<bool>() == true)
                return (entry, true);

            if (message?.StartsWith("NotFound:", StringComparison.Ordinal) == true)
                return (null, false);

            if (message?.StartsWith("VersionConflict:", StringComparison.Ordinal) == true)
                throw new KvVersionConflictException(message["VersionConflict:".Length..].Trim(), entry);

            throw new MilvaionKvException(message ?? $"The API answered {(int)response.StatusCode} {response.ReasonPhrase}.", response.StatusCode);
        }
    }

    private static JobKvEntry ToEntry(JsonObject data)
    {
        if (data == null)
            return null;

        return new JobKvEntry(data["namespace"]?.GetValue<string>(),
                              data["key"]?.GetValue<string>(),
                              data["value"]?.DeepClone(),
                              data["version"]?.GetValue<long>() ?? 0,
                              data["expiresAt"] is JsonValue expires && expires.TryGetValue<DateTime>(out var at) ? at : null);
    }
}
