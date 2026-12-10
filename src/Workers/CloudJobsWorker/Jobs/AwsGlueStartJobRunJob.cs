using Amazon.Glue;
using Amazon.Glue.Model;
using Amazon.Runtime;
using CloudJobsWorker.Options;
using CloudJobsWorker.Services;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Diagnostics;

namespace CloudJobsWorker.Jobs;

/// <summary>
/// Starts an AWS Glue job run and polls it until it ends (Kestra aws.glue.StartJobRun).
/// </summary>
public class AwsGlueStartJobRunJob(IOptions<CloudJobsWorkerOptions> options) : IAsyncJobWithResult<AwsGlueStartJobRunJobData, CloudJobResult>
{
    private readonly CloudJobsWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<CloudJobResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<AwsGlueStartJobRunJobData>() ?? throw new PermanentJobException("AwsGlueStartJobRunJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.JobName))
            throw new PermanentJobException("JobName is required.");

        var settings = CloudJobMapping.PollSettingsFor(data, _options);
        var connection = ConnectionResolver.Resolve("AWS", _options.Aws, data.ConnectionName, data.Connection, _options.AllowInlineConnections);
        var stopwatch = Stopwatch.StartNew();

        using var glue = AwsClients.Create<AmazonGlueClient, AmazonGlueConfig>(connection, (c, cfg) => new AmazonGlueClient(c, cfg), cfg => new AmazonGlueClient(cfg));

        var request = new StartJobRunRequest { JobName = data.JobName };

        if (data.Arguments is { Count: > 0 })
            request.Arguments = new Dictionary<string, string>(data.Arguments);

        if (!string.IsNullOrWhiteSpace(data.WorkerType))
            request.WorkerType = new WorkerType(data.WorkerType);

        if (data.NumberOfWorkers is > 0)
            request.NumberOfWorkers = data.NumberOfWorkers;

        if (data.JobTimeoutMinutes is > 0)
            request.Timeout = data.JobTimeoutMinutes;

        string runId;

        try
        {
            runId = (await glue.StartJobRunAsync(request, context.CancellationToken)).JobRunId;
        }
        catch (AmazonServiceException ex) when (AwsClients.IsPermanent(ex))
        {
            throw new PermanentJobException($"Glue refused to start job '{data.JobName}': {ex.ErrorCode} {ex.Message}", ex);
        }

        context.LogInformation($"Started Glue job '{data.JobName}' run {runId}");

        var result = new CloudJobResult { Provider = "Aws", Operation = "GlueStartJobRun", RunId = runId, State = "STARTING", Waited = data.Wait };

        if (!data.Wait)
        {
            result.DurationMs = stopwatch.ElapsedMilliseconds;
            return result;
        }

        var final = await RunPoller.WaitAsync($"Glue job '{data.JobName}' run {runId}",
            async ct =>
            {
                var run = (await glue.GetJobRunAsync(new GetJobRunRequest { JobName = data.JobName, RunId = runId }, ct)).JobRun;
                var state = run?.JobRunState?.Value ?? "UNKNOWN";

                return new RunStatus(RunStates.Glue(state), state, run?.ErrorMessage, new Dictionary<string, object>
                {
                    ["executionTimeSeconds"] = run?.ExecutionTime,
                    ["dpuSeconds"] = run?.DPUSeconds,
                    ["attempt"] = run?.Attempt
                });
            },
            settings,
            m => context.LogInformation(m),
            m => context.LogWarning(m),
            ct => glue.BatchStopJobRunAsync(new BatchStopJobRunRequest { JobName = data.JobName, JobRunIds = [runId] }, ct),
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
