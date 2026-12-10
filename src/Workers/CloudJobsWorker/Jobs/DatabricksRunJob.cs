using CloudJobsWorker.Options;
using CloudJobsWorker.Services;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;

namespace CloudJobsWorker.Jobs;

/// <summary>
/// Triggers a Databricks job with the Jobs API (run-now) and polls the run until it ends (Kestra databricks.job.*).
/// </summary>
public class DatabricksRunJob(IHttpClientFactory httpClientFactory, IOptions<CloudJobsWorkerOptions> options) : IAsyncJobWithResult<DatabricksRunJobData, CloudJobResult>
{
    private readonly CloudJobsWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<CloudJobResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<DatabricksRunJobData>() ?? throw new PermanentJobException("DatabricksRunJobData is required but was null.");

        if (data.JobId <= 0)
            throw new PermanentJobException("JobId is required.");

        var settings = CloudJobMapping.PollSettingsFor(data, _options);
        var connection = ConnectionResolver.Resolve("Databricks", _options.Databricks, data.ConnectionName, data.Connection, _options.AllowInlineConnections);

        if (!Uri.TryCreate(connection.Host?.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var host) || (host.Scheme != Uri.UriSchemeHttps && host.Scheme != Uri.UriSchemeHttp))
            throw new PermanentJobException("Databricks Host must be an absolute http(s) URL.");

        if (string.IsNullOrWhiteSpace(connection.Token))
            throw new PermanentJobException("Databricks connection has no Token.");

        var stopwatch = Stopwatch.StartNew();
        var client = httpClientFactory.CreateClient(CloudHttp.ClientName);

        Task<JsonObject> Send(HttpMethod method, string path, JsonObject body, CancellationToken ct)
            => CloudHttp.SendJsonAsync(client, method, new Uri(host, path), body, r => r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", connection.Token), "Databricks", ct);

        // The occurrence id makes a retried job attach to the run it already started.
        var started = await Send(HttpMethod.Post, "api/2.1/jobs/run-now",
                                 CloudJobMapping.DatabricksRunNow(data.JobId, data.JobParameters, data.NotebookParameters, context.OccurrenceId.ToString("N")),
                                 context.CancellationToken);

        var runId = started?["run_id"]?.GetValue<long>() ?? throw new InvalidOperationException("Databricks did not return a run id.");

        context.LogInformation($"Started Databricks job {data.JobId} run {runId}");

        var result = new CloudJobResult { Provider = "Databricks", Operation = "RunJob", RunId = runId.ToString(), State = "PENDING", Waited = data.Wait };

        if (!data.Wait)
        {
            result.DurationMs = stopwatch.ElapsedMilliseconds;
            return result;
        }

        var final = await RunPoller.WaitAsync($"Databricks run {runId}",
            async ct =>
            {
                var run = await Send(HttpMethod.Get, $"api/2.1/jobs/runs/get?run_id={runId}", null, ct);
                var state = run?["state"];
                var lifeCycle = state?["life_cycle_state"]?.GetValue<string>();
                var resultState = state?["result_state"]?.GetValue<string>();
                var phase = RunStates.Databricks(lifeCycle, resultState, data.AllowSuccessWithFailures);

                return new RunStatus(phase, phase == RunPhase.Running ? lifeCycle : resultState ?? lifeCycle, state?["state_message"]?.GetValue<string>(), new Dictionary<string, object>
                {
                    ["runPageUrl"] = run?["run_page_url"]?.GetValue<string>(),
                    ["lifeCycleState"] = lifeCycle,
                    ["resultState"] = resultState,
                    ["executionDurationMs"] = run?["execution_duration"]?.GetValue<long>()
                });
            },
            settings,
            m => context.LogInformation(m),
            m => context.LogWarning(m),
            ct => Send(HttpMethod.Post, "api/2.1/jobs/runs/cancel", new JsonObject { ["run_id"] = runId }, ct),
            context.CancellationToken);

        result.State = final.State;
        result.Succeeded = true;
        result.Message = final.Message;
        result.DurationMs = stopwatch.ElapsedMilliseconds;

        foreach (var (key, value) in final.Details ?? new Dictionary<string, object>())
            result.Details[key] = value;

        return result;
    }
}

/// <summary>
/// JSON over HTTP for the REST-based cloud jobs.
/// </summary>
public static class CloudHttp
{
    /// <summary>Name of the HttpClient the jobs use.</summary>
    public const string ClientName = "cloud-jobs";

    /// <summary>Timeout of one REST call.</summary>
    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(100);

    /// <summary>
    /// Sends a JSON request and returns the JSON object answer (null for an empty body). 4xx other than 408 and 429 fail the job
    /// permanently; other failures are left to retries.
    /// </summary>
    public static async Task<JsonObject> SendJsonAsync(HttpClient client, HttpMethod method, Uri uri, JsonObject body, Action<HttpRequestMessage> authorize, string service, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, uri);

        if (body != null)
            request.Content = JsonContent.Create(body);

        authorize?.Invoke(request);

        // The shared client has no timeout of its own (function calls set theirs), so each REST call gets one here.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);

        HttpResponseMessage response;
        string text;

        try
        {
            response = await client.SendAsync(request, timeout.Token);
            text = await response.Content.ReadAsStringAsync(timeout.Token);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"{service} did not answer {method} {uri.AbsolutePath} within {RequestTimeout.TotalSeconds:0} s.", ex);
        }

        using var _ = response;

        if (!response.IsSuccessStatusCode)
        {
            var status = (int)response.StatusCode;
            var message = $"{service} answered {status} {response.ReasonPhrase} for {method} {uri.AbsolutePath}: {CloudJobMapping.CutToBytes(text ?? "", 1024)}";

            if (status is >= 400 and < 500 and not 408 and not 429)
                throw new PermanentJobException(message);

            throw new HttpRequestException(message, null, response.StatusCode);
        }

        if (string.IsNullOrWhiteSpace(text))
            return null;

        return JsonNode.Parse(text) as JsonObject;
    }

    /// <summary>
    /// Reads a response body as UTF-8 text, at most <paramref name="maxBytes"/> of it.
    /// </summary>
    public static async Task<(string Text, bool Truncated)> ReadLimitedAsync(HttpContent content, int maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken);
        var buffer = new byte[Math.Min(maxBytes, 81920) + 1];
        using var collected = new MemoryStream();
        int read;

        while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            collected.Write(buffer, 0, read);

            if (collected.Length > maxBytes)
                break;
        }

        var truncated = collected.Length > maxBytes;
        var bytes = collected.GetBuffer().AsSpan(0, (int)Math.Min(collected.Length, maxBytes));

        return (System.Text.Encoding.UTF8.GetString(bytes), truncated);
    }
}
