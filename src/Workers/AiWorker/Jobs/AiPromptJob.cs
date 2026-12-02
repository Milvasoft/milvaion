using AiWorker.Options;
using Microsoft.Extensions.Options;
using Milvaion.Ai;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace AiWorker.Jobs;

/// <summary>
/// Sends one prompt to Claude, OpenAI (or an OpenAI-compatible API) or Gemini and returns the answer.
/// Workflow data mappings can pass the answer ("text") or a field of a JSON answer ("json.field") to the next step.
/// </summary>
public class AiPromptJob(IAiClient client, IOptions<AiWorkerOptions> options) : IAsyncJobWithResult<AiJobData, AiJobResult>
{
    private readonly IAiClient _client = client;
    private readonly AiWorkerOptions _options = options.Value;

    public async Task<AiJobResult> ExecuteAsync(IJobContext context)
    {
        var jobData = context.GetData<AiJobData>() ?? throw new PermanentJobException("AiJobData is required but was null");

        if (string.IsNullOrWhiteSpace(jobData.Prompt))
            throw new PermanentJobException("Prompt is required");

        var config = ResolveConfig(context, jobData, out var configName, out var connectionName);

        var apiKey = string.IsNullOrWhiteSpace(jobData.ApiKey) ? config.ApiKey : jobData.ApiKey;

        if (string.IsNullOrWhiteSpace(apiKey) && !config.AllowsMissingKey)
            throw new PermanentJobException($"No API key for '{configName}': set the secret of the AI connection, AiConfig:Providers:{configName}:ApiKey on the worker or ApiKey in the job data");

        var request = new AiCompletionRequest
        {
            ApiKey = apiKey,
            Model = string.IsNullOrWhiteSpace(jobData.Model) ? config.DefaultModel : jobData.Model.Trim(),
            SystemPrompt = AiPromptHelper.Render(jobData.SystemPrompt, jobData.Variables),
            Prompt = AiPromptHelper.Render(jobData.Prompt, jobData.Variables),
            MaxTokens = jobData.MaxTokens > 0 ? jobData.MaxTokens : 4096,
            Temperature = jobData.Temperature,
            Effort = jobData.Effort,
            JsonOutput = jobData.ResponseFormat == AiResponseFormat.Json,
        };

        context.LogInformation($"Sending prompt to '{configName}' ({config.Type}, model {request.Model ?? "default"})", new Dictionary<string, object>
        {
            { "ConfigName", configName },
            { "Provider", config.Type.ToString() },
            { "Model", request.Model },
            { "ResponseFormat", jobData.ResponseFormat.ToString() },
            { "PromptLength", request.Prompt.Length },
            { "MaxTokens", request.MaxTokens }
        });

        var stopwatch = Stopwatch.StartNew();

        AiCompletion completion;

        try
        {
            completion = await _client.CompleteAsync(config, request, context.CancellationToken);
        }
        catch (AiProviderException ex) when (ex.IsTransient)
        {
            context.LogWarning($"Transient AI provider error (will retry): {ex.Message}");

            throw new InvalidOperationException(ex.Message, ex);
        }
        catch (AiProviderException ex)
        {
            context.LogError($"AI provider error: {ex.Message}");

            throw new PermanentJobException(ex.Message, ex);
        }

        stopwatch.Stop();

        if (completion.StopReason == "max_tokens")
            context.LogWarning($"The answer was cut off at MaxTokens ({request.MaxTokens}). Raise MaxTokens if it is incomplete.");

        JsonNode parsedJson = null;

        if (request.JsonOutput)
        {
            parsedJson = AiPromptHelper.ParseJsonAnswer(completion.Text);

            if (parsedJson == null)
            {
                var reason = completion.StopReason == "max_tokens" ? " The answer was cut off at MaxTokens." : string.Empty;

                // A cut-off answer comes back cut off again; another sample of a malformed answer may be fine.
                if (completion.StopReason == "max_tokens")
                    throw new PermanentJobException($"The model did not return valid JSON.{reason}");

                throw new InvalidOperationException("The model did not return valid JSON.");
            }
        }

        context.LogInformation($"Answer received in {stopwatch.ElapsedMilliseconds} ms ({completion.InputTokens ?? 0} input, {completion.OutputTokens ?? 0} output tokens)");

        return new AiJobResult
        {
            Text = completion.Text,
            Json = parsedJson,
            Provider = config.Type.ToString(),
            ConfigName = configName,
            Connection = connectionName,
            Model = completion.Model ?? request.Model,
            StopReason = completion.StopReason,
            InputTokens = completion.InputTokens,
            OutputTokens = completion.OutputTokens,
            DurationMs = stopwatch.ElapsedMilliseconds
        };
    }

    /// <summary>
    /// The connection the API resolved at dispatch, or a configuration of this worker.
    /// </summary>
    private AiProviderConfig ResolveConfig(IJobContext context, AiJobData jobData, out string configName, out string usedConnection)
    {
        usedConnection = null;

        var connectionName = string.IsNullOrWhiteSpace(jobData.Connection) ? null : jobData.Connection.Trim();

        if (connectionName != null && context.GetData<AiJobConnection>()?.ResolvedConnection is { } connection)
        {
            configName = usedConnection = connectionName;

            return connection;
        }

        var requestedName = connectionName ?? jobData.ConfigName;
        var config = _options.Resolve(requestedName, out configName, jobData.Model);

        if (config == null)
        {
            var available = _options.Providers.Count == 0 ? "none configured" : string.Join(", ", _options.Providers.Keys);

            throw new PermanentJobException(connectionName != null
                ? $"AI connection '{connectionName}' not found in the job's project or in the worker's configuration. Available on the worker: {available}"
                : $"AI provider configuration '{requestedName ?? _options.DefaultConfigName}' not found. Available: {available}");
        }

        // A model picked from the dashboard list belongs to a configuration; sending it to another provider only fails there.
        if (!string.IsNullOrWhiteSpace(jobData.Model)
            && !config.GetModels().Contains(jobData.Model.Trim(), StringComparer.OrdinalIgnoreCase)
            && _options.Providers.FirstOrDefault(p => p.Value.GetModels().Contains(jobData.Model.Trim(), StringComparer.OrdinalIgnoreCase)).Key is { } owner)
            throw new PermanentJobException($"Model '{jobData.Model}' is configured under '{owner}', not '{configName}'. Set ConfigName to '{owner}' or leave it empty");

        return config;
    }
}
