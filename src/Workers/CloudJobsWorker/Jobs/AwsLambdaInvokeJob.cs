using Amazon.Lambda;
using Amazon.Lambda.Model;
using Amazon.Runtime;
using CloudJobsWorker.Options;
using CloudJobsWorker.Services;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Diagnostics;
using System.Text;

namespace CloudJobsWorker.Jobs;

/// <summary>
/// Invokes an AWS Lambda function (Kestra aws.lambda.Invoke): synchronously with its response as the result, or as an
/// asynchronous event.
/// </summary>
public class AwsLambdaInvokeJob(IOptions<CloudJobsWorkerOptions> options) : IAsyncJobWithResult<AwsLambdaInvokeJobData, CloudJobResult>
{
    private readonly CloudJobsWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<CloudJobResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<AwsLambdaInvokeJobData>() ?? throw new PermanentJobException("AwsLambdaInvokeJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.FunctionName))
            throw new PermanentJobException("FunctionName is required.");

        var connection = ConnectionResolver.Resolve("AWS", _options.Aws, data.ConnectionName, data.Connection, _options.AllowInlineConnections);
        var payload = CloudJobMapping.ToJson(data.Payload, "Payload");
        var stopwatch = Stopwatch.StartNew();

        using var lambda = AwsClients.Create<AmazonLambdaClient, AmazonLambdaConfig>(connection, (c, cfg) => new AmazonLambdaClient(c, cfg), cfg => new AmazonLambdaClient(cfg));

        var request = new InvokeRequest
        {
            FunctionName = data.FunctionName,
            Qualifier = string.IsNullOrWhiteSpace(data.Qualifier) ? null : data.Qualifier,
            InvocationType = data.InvocationType switch
            {
                LambdaInvocationType.Event => InvocationType.Event,
                LambdaInvocationType.DryRun => InvocationType.DryRun,
                _ => InvocationType.RequestResponse
            },
            Payload = payload
        };

        if (data.IncludeLogTail && data.InvocationType == LambdaInvocationType.RequestResponse)
            request.LogType = LogType.Tail;

        context.LogInformation($"Invoking Lambda function '{data.FunctionName}'{(request.Qualifier == null ? "" : $":{request.Qualifier}")} ({data.InvocationType})");

        InvokeResponse response;

        try
        {
            response = await lambda.InvokeAsync(request, context.CancellationToken);
        }
        catch (AmazonServiceException ex) when (AwsClients.IsPermanent(ex))
        {
            throw new PermanentJobException($"Lambda refused the invocation: {ex.ErrorCode} {ex.Message}", ex);
        }

        if (!string.IsNullOrEmpty(response.LogResult))
        {
            foreach (var line in Encoding.UTF8.GetString(Convert.FromBase64String(response.LogResult)).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                context.LogInformation($"[lambda] {line.TrimEnd('\r')}");
        }

        string responseText = null;

        if (response.Payload is { Length: > 0 } stream)
        {
            stream.Position = 0;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            responseText = await reader.ReadToEndAsync(context.CancellationToken);
        }

        var (output, truncated) = CloudJobMapping.ParseOutput(responseText, _options.MaxResultBytes);
        var failed = !string.IsNullOrEmpty(response.FunctionError);

        var result = new CloudJobResult
        {
            Provider = "Aws",
            Operation = "LambdaInvoke",
            RunId = response.ResponseMetadata?.RequestId,
            State = failed ? $"FunctionError:{response.FunctionError}" : response.StatusCode.ToString(),
            Waited = data.InvocationType != LambdaInvocationType.Event,
            Succeeded = data.InvocationType == LambdaInvocationType.Event ? null : !failed,
            DurationMs = stopwatch.ElapsedMilliseconds,
            Output = output,
            OutputTruncated = truncated,
            Details = new()
            {
                ["statusCode"] = response.StatusCode,
                ["executedVersion"] = response.ExecutedVersion
            }
        };

        if (failed && data.FailOnFunctionError)
            throw new RemoteRunFailedException($"Lambda function '{data.FunctionName}'", new RunStatus(RunPhase.Failed, response.FunctionError, CloudJobMapping.CutToBytes(responseText ?? "", 4096)));

        context.LogInformation($"Lambda answered {response.StatusCode}{(failed ? $" with function error {response.FunctionError}" : "")} in {stopwatch.ElapsedMilliseconds} ms");

        return result;
    }
}
