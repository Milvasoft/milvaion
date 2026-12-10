using Amazon.ECS;
using Amazon.ECS.Model;
using Amazon.Runtime;
using CloudJobsWorker.Options;
using CloudJobsWorker.Services;
using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Diagnostics;
using EcsKeyValuePair = Amazon.ECS.Model.KeyValuePair;

namespace CloudJobsWorker.Jobs;

/// <summary>
/// Runs an Amazon ECS task and polls it until it stops (Kestra aws.ecs RunTask). The task succeeds when its containers exit with 0.
/// </summary>
public class AwsEcsRunTaskJob(IOptions<CloudJobsWorkerOptions> options) : IAsyncJobWithResult<AwsEcsRunTaskJobData, CloudJobResult>
{
    private readonly CloudJobsWorkerOptions _options = options.Value;

    /// <inheritdoc/>
    public async System.Threading.Tasks.Task<CloudJobResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<AwsEcsRunTaskJobData>() ?? throw new PermanentJobException("AwsEcsRunTaskJobData is required but was null.");

        if (string.IsNullOrWhiteSpace(data.TaskDefinition))
            throw new PermanentJobException("TaskDefinition is required.");

        var settings = CloudJobMapping.PollSettingsFor(data, _options);
        var connection = ConnectionResolver.Resolve("AWS", _options.Aws, data.ConnectionName, data.Connection, _options.AllowInlineConnections);
        var stopwatch = Stopwatch.StartNew();
        var cluster = string.IsNullOrWhiteSpace(data.Cluster) ? null : data.Cluster;

        using var ecs = AwsClients.Create<AmazonECSClient, AmazonECSConfig>(connection, (c, cfg) => new AmazonECSClient(c, cfg), cfg => new AmazonECSClient(cfg));

        var request = new RunTaskRequest
        {
            Cluster = cluster,
            TaskDefinition = data.TaskDefinition,
            Count = 1,
            StartedBy = string.IsNullOrWhiteSpace(data.StartedBy) ? "milvaion" : data.StartedBy,
            // A retry of the same occurrence gets the same task back instead of starting a second one.
            ClientToken = context.OccurrenceId.ToString("N")
        };

        if (!string.IsNullOrWhiteSpace(data.LaunchType))
            request.LaunchType = new LaunchType(data.LaunchType.Trim().ToUpperInvariant());

        if (!string.IsNullOrWhiteSpace(data.PlatformVersion))
            request.PlatformVersion = data.PlatformVersion;

        if (data.Subnets is { Count: > 0 })
        {
            request.NetworkConfiguration = new NetworkConfiguration
            {
                AwsvpcConfiguration = new AwsVpcConfiguration
                {
                    Subnets = [.. data.Subnets],
                    SecurityGroups = data.SecurityGroups is { Count: > 0 } ? [.. data.SecurityGroups] : null,
                    AssignPublicIp = data.AssignPublicIp ? AssignPublicIp.ENABLED : AssignPublicIp.DISABLED
                }
            };
        }

        if (data.ContainerOverrides is { Count: > 0 })
        {
            request.Overrides = new TaskOverride
            {
                ContainerOverrides = [.. data.ContainerOverrides.Select(o => new ContainerOverride
                {
                    Name = o.Name,
                    Command = o.Command is { Count: > 0 } ? [.. o.Command] : null,
                    Environment = o.Environment is { Count: > 0 } ? [.. o.Environment.Select(e => new EcsKeyValuePair { Name = e.Key, Value = e.Value })] : null
                })]
            };
        }

        RunTaskResponse started;

        try
        {
            started = await ecs.RunTaskAsync(request, context.CancellationToken);
        }
        catch (AmazonServiceException ex) when (AwsClients.IsPermanent(ex))
        {
            throw new PermanentJobException($"ECS refused to run '{data.TaskDefinition}': {ex.ErrorCode} {ex.Message}", ex);
        }

        if (started.Failures is { Count: > 0 } failures)
            throw new PermanentJobException($"ECS could not place the task: {string.Join("; ", failures.Select(f => $"{f.Reason} {f.Detail}".Trim()))}");

        var taskArn = started.Tasks?.FirstOrDefault()?.TaskArn ?? throw new InvalidOperationException("ECS returned no task.");

        context.LogInformation($"Started ECS task {taskArn}");

        var result = new CloudJobResult { Provider = "Aws", Operation = "EcsRunTask", RunId = taskArn, State = started.Tasks[0].LastStatus, Waited = data.Wait };

        if (!data.Wait)
        {
            result.DurationMs = stopwatch.ElapsedMilliseconds;
            return result;
        }

        var final = await RunPoller.WaitAsync($"ECS task {taskArn}",
            async ct =>
            {
                var described = await ecs.DescribeTasksAsync(new DescribeTasksRequest { Cluster = cluster, Tasks = [taskArn] }, ct);
                var task = described.Tasks?.FirstOrDefault();

                if (task == null)
                    return new RunStatus(RunPhase.Running, "UNKNOWN", described.Failures?.FirstOrDefault()?.Reason);

                var containers = (task.Containers ?? []).Select(c => (c.Name, c.ExitCode, c.Reason)).ToList();
                var (phase, reason) = RunStates.Ecs(task.LastStatus, task.StopCode?.Value, task.StoppedReason, containers);

                return new RunStatus(phase, task.LastStatus, reason ?? task.StoppedReason, new Dictionary<string, object>
                {
                    ["stopCode"] = task.StopCode?.Value,
                    ["stoppedReason"] = task.StoppedReason,
                    ["exitCodes"] = containers.ToDictionary(c => c.Name ?? "", c => (object)c.ExitCode)
                });
            },
            settings,
            m => context.LogInformation(m),
            m => context.LogWarning(m),
            ct => ecs.StopTaskAsync(new StopTaskRequest { Cluster = cluster, Task = taskArn, Reason = "Stopped by Milvaion" }, ct),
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
