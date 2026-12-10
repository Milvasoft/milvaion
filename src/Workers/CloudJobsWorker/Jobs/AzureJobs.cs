using Azure.Core;
using Azure.Identity;
using CloudJobsWorker.Options;
using CloudJobsWorker.Services;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CloudJobsWorker.Jobs;

/// <summary>
/// Starts an Azure Container Apps job execution through Azure Resource Manager and polls it until it ends.
/// </summary>
public class AzureContainerAppsJobStartJob(IHttpClientFactory httpClientFactory, IOptions<CloudJobsWorkerOptions> options) : IAsyncJobWithResult<AzureContainerAppsJobStartJobData, CloudJobResult>
{
    private const string _defaultManagementEndpoint = "https://management.azure.com";

    private readonly CloudJobsWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<CloudJobResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<AzureContainerAppsJobStartJobData>() ?? throw new PermanentJobException("AzureContainerAppsJobStartJobData is required but was null.");
        var settings = CloudJobMapping.PollSettingsFor(data, _options);
        var connection = ConnectionResolver.Resolve("Azure", _options.Azure, data.ConnectionName, data.Connection, _options.AllowInlineConnections);
        var jobPath = CloudJobMapping.ContainerAppsJobPath(connection.SubscriptionId, data.ResourceGroup, data.JobName);
        var apiVersion = string.IsNullOrWhiteSpace(data.ApiVersion) ? "2024-03-01" : data.ApiVersion.Trim();
        var endpoint = new Uri((string.IsNullOrWhiteSpace(connection.ManagementEndpoint) ? _defaultManagementEndpoint : connection.ManagementEndpoint).TrimEnd('/') + "/");
        var credential = AzureCredentials.Create(connection.TenantId, connection.ClientId, connection.ClientSecret);
        var scope = new TokenRequestContext([new Uri(endpoint, ".default").ToString()]);
        var client = httpClientFactory.CreateClient(CloudHttp.ClientName);
        var stopwatch = Stopwatch.StartNew();

        async Task<JsonObject> Send(HttpMethod method, string path, JsonObject body, CancellationToken ct)
        {
            var token = await credential.GetTokenAsync(scope, ct);

            return await CloudHttp.SendJsonAsync(client, method, new Uri(endpoint, $"{path.TrimStart('/')}?api-version={Uri.EscapeDataString(apiVersion)}"), body,
                                                 r => r.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token), "Azure Resource Manager", ct);
        }

        var templateJson = CloudJobMapping.ToJson(data.TemplateOverride, "TemplateOverride");
        var startBody = templateJson == null ? null : JsonNode.Parse(templateJson) as JsonObject ?? throw new PermanentJobException("TemplateOverride must be a JSON object.");

        JsonObject started;

        try
        {
            started = await Send(HttpMethod.Post, $"{jobPath}/start", startBody, context.CancellationToken);
        }
        catch (AuthenticationFailedException ex)
        {
            throw new PermanentJobException($"Azure sign-in failed: {ex.Message}", ex);
        }

        var executionName = started?["name"]?.GetValue<string>()
                            ?? started?["id"]?.GetValue<string>()?.Split('/').LastOrDefault()
                            ?? throw new InvalidOperationException("Azure did not return the name of the job execution.");

        context.LogInformation($"Started Container Apps job '{data.JobName}' execution {executionName}");

        var result = new CloudJobResult { Provider = "Azure", Operation = "ContainerAppsJobStart", RunId = executionName, State = "Running", Waited = data.Wait };

        if (!data.Wait)
        {
            result.DurationMs = stopwatch.ElapsedMilliseconds;
            return result;
        }

        var executionPath = $"{jobPath}/executions/{Uri.EscapeDataString(executionName)}";

        var final = await RunPoller.WaitAsync($"Container Apps job '{data.JobName}' execution {executionName}",
            async ct =>
            {
                var execution = await Send(HttpMethod.Get, executionPath, null, ct);
                var properties = execution?["properties"];
                var status = properties?["status"]?.GetValue<string>() ?? "Unknown";

                return new RunStatus(RunStates.ContainerApps(status), status, null, new Dictionary<string, object>
                {
                    ["startTime"] = properties?["startTime"]?.GetValue<string>(),
                    ["endTime"] = properties?["endTime"]?.GetValue<string>()
                });
            },
            settings,
            m => context.LogInformation(m),
            m => context.LogWarning(m),
            ct => Send(HttpMethod.Post, $"{executionPath}/stop", null, ct),
            context.CancellationToken);

        result.State = final.State;
        result.Succeeded = true;
        result.DurationMs = stopwatch.ElapsedMilliseconds;

        foreach (var (key, value) in final.Details ?? new Dictionary<string, object>())
            result.Details[key] = value;

        return result;
    }
}

/// <summary>
/// Calls an HTTP-triggered Azure Function with its function key.
/// </summary>
public class AzureFunctionInvokeJob(IHttpClientFactory httpClientFactory, IOptions<CloudJobsWorkerOptions> options) : IAsyncJobWithResult<AzureFunctionInvokeJobData, CloudJobResult>
{
    private readonly CloudJobsWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<CloudJobResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<AzureFunctionInvokeJobData>() ?? throw new PermanentJobException("AzureFunctionInvokeJobData is required but was null.");

        if (!string.IsNullOrWhiteSpace(data.Url) && !_options.AllowInlineConnections)
            throw new PermanentJobException("This worker does not allow function URLs in job data (AllowInlineConnections is false). Use a configured function app and FunctionName.");

        AzureFunctionConnection connection;

        if (!string.IsNullOrWhiteSpace(data.Url))
        {
            // A configured function key never goes to an address the job chose.
            if (!string.IsNullOrWhiteSpace(data.ConnectionName))
                throw new PermanentJobException("Give either Url (with the key in Connection.FunctionKey) or ConnectionName with FunctionName, not both.");

            connection = data.Connection ?? new AzureFunctionConnection();
        }
        else
        {
            connection = ConnectionResolver.Resolve("Azure Functions", _options.AzureFunctions, data.ConnectionName, data.Connection, _options.AllowInlineConnections);
        }

        var uri = CloudJobMapping.FunctionUri(connection.BaseUrl, data.FunctionName, data.Url, data.Query);
        var client = httpClientFactory.CreateClient(CloudHttp.ClientName);
        var stopwatch = Stopwatch.StartNew();

        using var request = new HttpRequestMessage(new HttpMethod(data.Method.ToString()), uri);

        if (!string.IsNullOrWhiteSpace(connection.FunctionKey))
            request.Headers.TryAddWithoutValidation("x-functions-key", connection.FunctionKey);

        if (data.Headers != null)
        {
            foreach (var (name, value) in data.Headers)
                request.Headers.TryAddWithoutValidation(name, value);
        }

        var payload = CloudJobMapping.ToPayload(data.Body);

        if (payload != null)
        {
            var isJson = data.Body is not string && data.Body is not JsonElement { ValueKind: JsonValueKind.String };
            var contentType = string.IsNullOrWhiteSpace(data.ContentType) ? (isJson ? "application/json" : "text/plain") : data.ContentType;

            request.Content = new StringContent(payload, Encoding.UTF8);
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        }

        context.LogInformation($"Calling Azure Function {data.Method} {uri.GetLeftPart(UriPartial.Path)}");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, data.TimeoutSeconds)));

        HttpResponseMessage response;

        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        }
        catch (OperationCanceledException ex) when (!context.CancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The function did not answer within {data.TimeoutSeconds} s.", ex);
        }

        using (response)
        {
            var text = await CloudHttp.ReadLimitedAsync(response.Content, _options.MaxResultBytes, timeout.Token);
            var (output, truncated) = CloudJobMapping.ParseOutput(text.Text, _options.MaxResultBytes);
            var status = (int)response.StatusCode;

            context.LogInformation($"Function answered {status} {response.ReasonPhrase} in {stopwatch.ElapsedMilliseconds} ms");

            if (!response.IsSuccessStatusCode && data.FailOnErrorStatus)
            {
                var message = $"Function answered {status} {response.ReasonPhrase}: {CloudJobMapping.CutToBytes(text.Text ?? "", 1024)}";

                if (status is >= 400 and < 500 and not 408 and not 429)
                    throw new PermanentJobException(message);

                throw new HttpRequestException(message, null, response.StatusCode);
            }

            return new CloudJobResult
            {
                Provider = "Azure",
                Operation = "FunctionInvoke",
                RunId = response.Headers.TryGetValues("x-ms-invocation-id", out var ids) ? ids.FirstOrDefault() : null,
                State = status.ToString(),
                Waited = true,
                Succeeded = response.IsSuccessStatusCode,
                DurationMs = stopwatch.ElapsedMilliseconds,
                Output = output,
                OutputTruncated = truncated || text.Truncated,
                Details = new()
                {
                    ["statusCode"] = status,
                    ["contentType"] = response.Content.Headers.ContentType?.ToString()
                }
            };
        }
    }
}

/// <summary>
/// Azure credentials.
/// </summary>
public static class AzureCredentials
{
    /// <summary>
    /// A service principal when there is a secret, otherwise the default Azure credential chain (managed identity,
    /// workload identity, environment), with the client id as user-assigned managed identity.
    /// </summary>
    public static TokenCredential Create(string tenantId, string clientId, string clientSecret)
    {
        if (!string.IsNullOrWhiteSpace(clientSecret))
        {
            if (string.IsNullOrWhiteSpace(tenantId) || string.IsNullOrWhiteSpace(clientId))
                throw new PermanentJobException("A client secret needs TenantId and ClientId.");

            return new ClientSecretCredential(tenantId, clientId, clientSecret);
        }

        var options = new DefaultAzureCredentialOptions();

        if (!string.IsNullOrWhiteSpace(clientId))
            options.ManagedIdentityClientId = clientId;

        if (!string.IsNullOrWhiteSpace(tenantId))
            options.TenantId = tenantId;

        return new DefaultAzureCredential(options);
    }
}
