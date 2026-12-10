using CloudJobsWorker.Options;
using CloudJobsWorker.Services;
using Google.Apis.Auth.OAuth2;
using Google.Cloud.Run.V2;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Diagnostics;

namespace CloudJobsWorker.Jobs;

/// <summary>
/// Executes a Google Cloud Run job and polls the execution until it completes.
/// </summary>
public class GcpCloudRunJobExecuteJob(IOptions<CloudJobsWorkerOptions> options) : IAsyncJobWithResult<GcpCloudRunJobExecuteJobData, CloudJobResult>
{
    private readonly CloudJobsWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async Task<CloudJobResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<GcpCloudRunJobExecuteJobData>() ?? throw new PermanentJobException("GcpCloudRunJobExecuteJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.JobName))
            throw new PermanentJobException("JobName is required.");

        var settings = CloudJobMapping.PollSettingsFor(data, _options);
        var connection = ConnectionResolver.Resolve("Google Cloud", _options.Gcp, data.ConnectionName, data.Connection, _options.AllowInlineConnections);
        var jobName = ParseJobName(data.JobName, connection.ProjectId, string.IsNullOrWhiteSpace(data.Region) ? connection.Region : data.Region);
        var credential = string.IsNullOrWhiteSpace(connection.CredentialsJson) ? null : CredentialFactory.FromJson<ServiceAccountCredential>(connection.CredentialsJson).ToGoogleCredential();
        var stopwatch = Stopwatch.StartNew();

        var jobs = await new JobsClientBuilder { GoogleCredential = credential }.BuildAsync(context.CancellationToken);
        var executions = await new ExecutionsClientBuilder { GoogleCredential = credential }.BuildAsync(context.CancellationToken);

        var request = new RunJobRequest { Name = jobName };

        if (data.Args is { Count: > 0 } || data.Environment is { Count: > 0 } || data.TaskCount is > 0 || data.TaskTimeoutSeconds is > 0)
        {
            var overrides = new RunJobRequest.Types.Overrides();

            if (data.Args is { Count: > 0 } || data.Environment is { Count: > 0 })
            {
                var container = new RunJobRequest.Types.Overrides.Types.ContainerOverride();

                if (!string.IsNullOrWhiteSpace(data.ContainerName))
                    container.Name = data.ContainerName;

                if (data.Args is { Count: > 0 })
                    container.Args.AddRange(data.Args);

                foreach (var (name, value) in data.Environment ?? [])
                    container.Env.Add(new EnvVar { Name = name, Value = value ?? "" });

                overrides.ContainerOverrides.Add(container);
            }

            if (data.TaskCount is > 0)
                overrides.TaskCount = data.TaskCount.Value;

            if (data.TaskTimeoutSeconds is > 0)
                overrides.Timeout = Duration.FromTimeSpan(TimeSpan.FromSeconds(data.TaskTimeoutSeconds.Value));

            request.Overrides = overrides;
        }

        Google.LongRunning.Operation<Execution, Execution> operation;

        try
        {
            operation = await jobs.RunJobAsync(request, Google.Api.Gax.Grpc.CallSettings.FromCancellationToken(context.CancellationToken));
        }
        catch (RpcException ex) when (ex.StatusCode is StatusCode.NotFound or StatusCode.PermissionDenied or StatusCode.InvalidArgument or StatusCode.Unauthenticated or StatusCode.FailedPrecondition)
        {
            throw new PermanentJobException($"Cloud Run refused to run '{jobName}': {ex.Status.Detail}", ex);
        }

        var executionName = operation.Metadata?.Name;

        context.LogInformation($"Started Cloud Run job '{jobName}'{(executionName == null ? "" : $" execution {executionName}")}");

        var result = new CloudJobResult { Provider = "Gcp", Operation = "CloudRunJobExecute", RunId = executionName ?? operation.Name, State = "RUNNING", Waited = data.Wait };

        if (!data.Wait)
        {
            result.DurationMs = stopwatch.ElapsedMilliseconds;
            return result;
        }

        var final = await RunPoller.WaitAsync($"Cloud Run execution {executionName ?? operation.Name}",
            async ct =>
            {
                if (executionName == null)
                {
                    // Without the execution's name, follow the long-running operation instead.
                    operation = await operation.PollOnceAsync(Google.Api.Gax.Grpc.CallSettings.FromCancellationToken(ct));
                    executionName = operation.Metadata?.Name;

                    if (!operation.IsCompleted)
                        return new RunStatus(RunPhase.Running, "RUNNING");

                    return operation.IsFaulted
                        ? new RunStatus(RunPhase.Failed, "FAILED", operation.Exception?.Message)
                        : ToStatus(operation.Result);
                }

                return ToStatus(await executions.GetExecutionAsync(executionName, Google.Api.Gax.Grpc.CallSettings.FromCancellationToken(ct)));
            },
            settings,
            m => context.LogInformation(m),
            m => context.LogWarning(m),
            async ct =>
            {
                if (executionName == null)
                    throw new InvalidOperationException("the execution name is not known yet");

                await executions.CancelExecutionAsync(new CancelExecutionRequest { Name = executionName }, Google.Api.Gax.Grpc.CallSettings.FromCancellationToken(ct));
            },
            context.CancellationToken);

        result.RunId = executionName ?? result.RunId;
        result.State = final.State;
        result.Succeeded = true;
        result.Message = final.Message;
        result.DurationMs = stopwatch.ElapsedMilliseconds;

        foreach (var (key, value) in final.Details ?? new Dictionary<string, object>())
            result.Details[key] = value;

        return result;
    }

    private static RunStatus ToStatus(Execution execution)
    {
        var completed = execution.Conditions.FirstOrDefault(c => c.Type == "Completed");
        var phase = RunStates.CloudRun(execution.CompletionTime != null, execution.FailedCount, execution.CancelledCount, completed?.State.ToString());
        var state = phase switch
        {
            RunPhase.Succeeded => "SUCCEEDED",
            RunPhase.Failed => execution.CancelledCount > 0 ? "CANCELLED" : "FAILED",
            _ => execution.RunningCount > 0 ? "RUNNING" : "PENDING"
        };

        return new RunStatus(phase, state, completed?.Message, new Dictionary<string, object>
        {
            ["taskCount"] = execution.TaskCount,
            ["succeededCount"] = execution.SucceededCount,
            ["failedCount"] = execution.FailedCount,
            ["cancelledCount"] = execution.CancelledCount,
            ["logUri"] = execution.LogUri
        });
    }

    private static string ParseJobName(string job, string projectId, string region)
    {
        job = job.Trim();

        if (job.StartsWith("projects/", StringComparison.Ordinal))
            return job;

        if (string.IsNullOrWhiteSpace(projectId) || string.IsNullOrWhiteSpace(region))
            throw new PermanentJobException("A bare Cloud Run job id needs the connection's ProjectId and a Region.");

        return JobName.FromProjectLocationJob(projectId, region, job).ToString();
    }
}
