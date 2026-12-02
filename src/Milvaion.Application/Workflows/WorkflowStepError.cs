using System.Text.RegularExpressions;

namespace Milvaion.Application.Workflows;

/// <summary>
/// What expressions read as the error of a step.
/// </summary>
public static partial class WorkflowStepError
{
    // What the worker SDKs put around the error of a job: "Max retries (n) exceeded. Original exception: ",
    // "[PERMANENT FAILURE] " and "Type: ...\nMessage: ...\nStackTrace: ...".
    [GeneratedRegex(@"\A(?:Max retries \(\d+\) exceeded\. Original exception: )?(?:\[PERMANENT FAILURE\] )?(?:Type: [^\n]*\nMessage: (?<message>.*?)\r?\nStackTrace:|(?<message>.*)\z)", RegexOptions.Singleline)]
    private static partial Regex Pattern();

    /// <summary>
    /// The error of the job itself, without the worker's additions and the stack trace.
    /// </summary>
    public static string GetMessage(string exception) => exception == null ? null : Pattern().Match(exception).Groups["message"].Value;
}
