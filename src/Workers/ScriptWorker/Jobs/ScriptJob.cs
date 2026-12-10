using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using ScriptWorker.Options;
using ScriptWorker.Runners;
using ScriptWorker.Services;
using System.Text;

namespace ScriptWorker.Jobs;

/// <summary>
/// Runs inline code in a chosen language, in a new container (default) or on the worker's machine. Output lines go to
/// the occurrence log; outputs the code returns become the job result; the exit code decides the outcome.
/// </summary>
public class ScriptJob(IOptions<ScriptWorkerOptions> options, DockerScriptRunner dockerRunner, ProcessScriptRunner processRunner) : IAsyncJobWithResult<ScriptJobData, ScriptResult>
{
    private const int _stdoutTailChars = 8192;
    private const int _stderrTailChars = 4096;

    private readonly ScriptWorkerOptions _options = options.Value;

    public async Task<ScriptResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<ScriptJobData>() ?? throw new PermanentJobException("ScriptJobData is required but was null");

        ScriptRunSettings.EnsureRunnerAllowed(data, _options);

        var timeoutSeconds = ScriptRunSettings.ResolveTimeoutSeconds(data, _options);

        using var timeout = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken, timeout.Token);

        if (timeoutSeconds > 0)
            timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        var outputs = new ScriptOutputs(_options.MaxOutputBytes);
        var stdoutTail = new StringBuilder();
        var stderrTail = new StringBuilder();
        var logged = 0;
        var skipped = 0;
        var gate = new Lock();

        void OnLine(string line, bool isError)
        {
            if (!isError)
            {
                var capture = outputs.TryCaptureLine(line);

                switch (capture.Status)
                {
                    case OutputCaptureStatus.Captured:
                        // The values are not logged: they can carry data the job should not put in logs.
                        context.LogInformation($"Output set: {string.Join(", ", capture.Keys)}");
                        return;
                    case OutputCaptureStatus.Invalid:
                    case OutputCaptureStatus.TooLarge:
                        context.LogWarning($"Output line ignored: {capture.Error}");
                        return;
                }
            }

            lock (gate)
            {
                Append(isError ? stderrTail : stdoutTail, line, isError ? _stderrTailChars : _stdoutTailChars);

                if (_options.MaxLoggedLines > 0 && logged >= _options.MaxLoggedLines)
                {
                    skipped++;
                    return;
                }

                logged++;
            }

            if (isError)
                context.LogWarning(line, new Dictionary<string, object> { ["Stream"] = "stderr" });
            else
                context.LogInformation(line);
        }

        void Log(string message) => context.LogInformation(message);

        RunOutcome outcome;
        string image = null;

        try
        {
            if (data.Runner == ScriptRunnerKind.Docker)
            {
                var plan = ScriptPlanBuilder.Build(data, _options, DockerScriptRunner.ContainerWorkDir, posix: true, isContainer: true);
                var settings = ScriptRunSettings.ResolveDocker(data, _options, plan.HasDependencies);
                image = settings.Image;

                context.LogInformation($"Running {data.Language} script in container image {settings.Image} (network: {settings.NetworkMode})");

                outcome = await dockerRunner.RunAsync(plan, settings, context.OccurrenceId, _options.MaxOutputBytes, OnLine, Log, linked.Token);
            }
            else
            {
                var workDir = ProcessScriptRunner.CreateWorkDir(_options, context.OccurrenceId);

                try
                {
                    var plan = ScriptPlanBuilder.Build(data, _options, workDir, posix: !OperatingSystem.IsWindows(), isContainer: false);

                    context.LogWarning($"Running {data.Language} script directly on the worker's machine (Process runner)");

                    outcome = await processRunner.RunAsync(plan, _options.Process, _options.MaxOutputBytes, OnLine, Log, linked.Token);
                }
                finally
                {
                    ProcessScriptRunner.DeleteWorkDir(workDir, Log);
                }
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !context.CancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"The script did not finish within {timeoutSeconds} seconds and was stopped.");
        }

        if (skipped > 0)
            context.LogWarning($"{skipped} more output line(s) were not logged (Script:MaxLoggedLines is {_options.MaxLoggedLines}).");

        if (outcome.OutputsFileContent != null)
        {
            var capture = outputs.CaptureFile(outcome.OutputsFileContent);

            if (capture.Status == OutputCaptureStatus.Captured && capture.Keys.Count > 0)
                context.LogInformation($"Outputs file set: {string.Join(", ", capture.Keys)}");
            else if (capture.Status is OutputCaptureStatus.Invalid or OutputCaptureStatus.TooLarge)
                context.LogWarning($"Outputs file ignored: {capture.Error}");
        }

        context.LogInformation($"Script exited with code {outcome.ExitCode} after {outcome.DurationMs} ms");

        if (outcome.ExitCode == 0)
        {
            return new ScriptResult
            {
                ExitCode = outcome.ExitCode,
                Outputs = outputs.ToDictionary(),
                Output = stdoutTail.ToString(),
                DurationMs = outcome.DurationMs,
                Runner = data.Runner.ToString(),
                Image = image,
            };
        }

        var message = $"Script exited with code {outcome.ExitCode}.";

        if (stderrTail.Length > 0)
            message += $" Error output:\n{stderrTail}";

        throw new ScriptFailedException(message, outcome.ExitCode);
    }

    private static void Append(StringBuilder builder, string line, int capacity)
    {
        if (builder.Length > 0)
            builder.Append('\n');

        builder.Append(line);

        if (builder.Length > capacity)
            builder.Remove(0, builder.Length - capacity);
    }
}

/// <summary>
/// A script exited with a non-zero code; the job is retried as the consumer's retry settings say.
/// </summary>
public class ScriptFailedException(string message, int exitCode) : Exception(message)
{
    /// <summary>
    /// Exit code of the script.
    /// </summary>
    public int ExitCode { get; } = exitCode;
}
