using ContainerWorker.Services;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using System.Text;

namespace ContainerWorker.Jobs;

/// <summary>
/// Sends container output lines to the occurrence log, takes <c>::milvaion-output::</c> lines as outputs, and keeps the
/// end of standard output and standard error for the result and the failure message.
/// </summary>
public sealed class OutputLogger(IJobContext context, int maxLoggedLines, int maxOutputBytes, int stdoutTailChars)
{
    private const int _stderrTailChars = 4096;

    private readonly StringBuilder _stdout = new();
    private readonly StringBuilder _stderr = new();
    private readonly Lock _gate = new();
    private int _logged;
    private int _skipped;

    /// <summary>
    /// Outputs collected so far.
    /// </summary>
    public ContainerOutputs Outputs { get; } = new(maxOutputBytes);

    /// <summary>
    /// The end of standard output.
    /// </summary>
    public string StandardOutputTail
    {
        get
        {
            lock (_gate)
                return _stdout.ToString();
        }
    }

    /// <summary>
    /// The end of standard error.
    /// </summary>
    public string StandardErrorTail
    {
        get
        {
            lock (_gate)
                return _stderr.ToString();
        }
    }

    /// <summary>
    /// Handles one line.
    /// </summary>
    public void OnLine(string line, bool isError)
    {
        if (!isError)
        {
            OutputCapture capture;

            lock (_gate)
                capture = Outputs.TryCaptureLine(line);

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

        lock (_gate)
        {
            Append(isError ? _stderr : _stdout, line, isError ? _stderrTailChars : stdoutTailChars);

            if (maxLoggedLines > 0 && _logged >= maxLoggedLines)
            {
                _skipped++;
                return;
            }

            _logged++;
        }

        if (isError)
            context.LogWarning(line, new Dictionary<string, object> { ["Stream"] = "stderr" });
        else
            context.LogInformation(line);
    }

    /// <summary>
    /// Takes the content of an outputs file.
    /// </summary>
    public void CaptureFile(string content)
    {
        OutputCapture capture;

        lock (_gate)
            capture = Outputs.CaptureFile(content);

        if (capture.Status == OutputCaptureStatus.Captured && capture.Keys.Count > 0)
            context.LogInformation($"Outputs file set: {string.Join(", ", capture.Keys)}");
        else if (capture.Status is OutputCaptureStatus.Invalid or OutputCaptureStatus.TooLarge)
            context.LogWarning($"Outputs file ignored: {capture.Error}");
    }

    /// <summary>
    /// Logs how many lines were not logged, if any.
    /// </summary>
    public void LogSkipped()
    {
        if (_skipped > 0)
            context.LogWarning($"{_skipped} more output line(s) were not logged (ContainerWorker:MaxLoggedLines is {maxLoggedLines}).");
    }

    private static void Append(StringBuilder builder, string line, int capacity)
    {
        if (builder.Length > 0)
            builder.Append('\n');

        builder.Append(line);

        if (capacity > 0 && builder.Length > capacity)
            builder.Remove(0, builder.Length - capacity);
    }
}

/// <summary>
/// A container or Kubernetes Job ended with a failure; the job is retried as the consumer's retry settings say.
/// </summary>
public class ContainerFailedException(string message, long? exitCode = null) : Exception(message)
{
    /// <summary>
    /// Exit code of the container, when known.
    /// </summary>
    public long? ExitCode { get; } = exitCode;
}
