using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.ChaosTests.Infrastructure;

/// <summary>
/// The parts of the Milvaion REST API the suite uses, called the way a user or a script would.
/// </summary>
public sealed class MilvaionClient(string baseUrl) : IDisposable
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http = new() { BaseAddress = new Uri(baseUrl), Timeout = TimeSpan.FromSeconds(30) };
    private string _password;

    public string BaseUrl { get; } = baseUrl;

    public async Task CompleteSetupAsync(string token, string password)
        => await SendAsync<bool>(HttpMethod.Post, "setup/complete", new { token, password }, authenticate: false);

    public async Task LoginAsync(string password)
    {
        _password = password;

        var data = await SendAsync<JsonNode>(HttpMethod.Post, "account/login", new { userName = "rootuser", password, deviceId = "chaos-suite" }, authenticate: false);

        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", data["token"]!["accessToken"]!.GetValue<string>());
    }

    public async Task<string> CreateApiKeyAsync(string name, params int[] permissionIds)
    {
        var data = await SendAsync<JsonNode>(HttpMethod.Post, "apikeys/apiKey", new { name, permissionIdList = permissionIds });

        return data["key"]!.GetValue<string>();
    }

    public async Task<bool> IsWorkerActiveAsync(string workerId)
    {
        using var response = await _http.GetAsync($"api/v1/workers/worker?workerId={Uri.EscapeDataString(workerId)}");

        if (!response.IsSuccessStatusCode)
            return false;

        var body = await response.Content.ReadFromJsonAsync<JsonNode>(_json);

        return body?["isSuccess"]?.GetValue<bool>() == true && body["data"] is JsonObject data && data["status"]?.ToString() is "0" or "Active";
    }

    /// <summary>
    /// Creates a job. A one-time job without <paramref name="executeAt"/> is parked an hour ahead and only runs when triggered.
    /// </summary>
    public async Task<Guid> CreateJobAsync(string workerId,
                                           string jobName,
                                           object jobData = null,
                                           DateTime? executeAt = null,
                                           string cron = null,
                                           int? zombieTimeoutMinutes = null,
                                           int? executionTimeoutSeconds = null,
                                           string displayName = null,
                                           int concurrentExecutionPolicy = 0)
        => await SendAsync<Guid>(HttpMethod.Post, "jobs/job", new
        {
            displayName = displayName ?? $"chaos {jobName} {Guid.NewGuid():N}"[..40],
            workerId,
            selectedJobName = jobName,
            jobData = jobData == null ? null : JsonSerializer.Serialize(jobData, _json),
            executeAt = (executeAt ?? DateTime.UtcNow.AddHours(1)).ToString("O"),
            cronExpression = cron,
            zombieTimeoutMinutes,
            executionTimeoutSeconds,
            concurrentExecutionPolicy,
            isActive = true,
        });

    /// <summary>
    /// Runs a job now. Returns the occurrence id.
    /// </summary>
    public async Task<Guid> TriggerAsync(Guid jobId)
        => await SendAsync<Guid>(HttpMethod.Post, "jobs/job/trigger", new { jobId, reason = "chaos suite" });

    /// <summary>
    /// Deletes a job. The API refuses while an occurrence of the job is queued or running, which for a recurring job
    /// is only a moment, so that answer is retried for a while.
    /// </summary>
    public async Task DeleteJobAsync(Guid jobId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(30);

        while (true)
        {
            try
            {
                await SendAsync<Guid>(HttpMethod.Delete, $"jobs/job?jobId={jobId}", null);

                return;
            }
            catch (HttpRequestException ex) when (ex.Message.Contains("running or queued", StringComparison.OrdinalIgnoreCase) && DateTime.UtcNow < deadline)
            {
                await Task.Delay(250);
            }
        }
    }

    public async Task<Guid> CreateWorkflowAsync(object command)
        => await SendAsync<Guid>(HttpMethod.Post, "workflows/workflow", command);

    public async Task<Guid> TriggerWorkflowAsync(Guid workflowId)
    {
        var data = await SendAsync<JsonNode>(HttpMethod.Post, "workflows/workflow/trigger", new { workflowId, reason = "chaos suite" });

        return data is JsonObject obj ? Guid.Parse(obj["id"]!.ToString()) : Guid.Parse(data!.ToString());
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, object body, bool authenticate = true, bool retried = false)
    {
        using var request = new HttpRequestMessage(method, $"api/v1/{path}") { Content = body == null ? null : JsonContent.Create(body, options: _json) };

        if (!authenticate)
            request.Headers.Authorization = null;

        using var response = await _http.SendAsync(request);

        if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized && authenticate && !retried && _password != null)
        {
            await LoginAsync(_password);

            return await SendAsync<T>(method, path, body, authenticate, retried: true);
        }

        var text = await response.Content.ReadAsStringAsync();

        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"{method} {path} answered {(int)response.StatusCode}: {text}");

        var node = JsonNode.Parse(text);

        if (node?["isSuccess"]?.GetValue<bool>() != true)
            throw new HttpRequestException($"{method} {path} failed: {text}");

        return node["data"] is { } data ? data.Deserialize<T>(_json) : default;
    }

    public void Dispose() => _http.Dispose();
}
