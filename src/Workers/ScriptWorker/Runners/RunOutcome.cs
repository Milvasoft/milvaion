namespace ScriptWorker.Runners;

/// <summary>
/// Outcome of a run.
/// </summary>
/// <param name="ExitCode">Exit code of the last step that ran.</param>
/// <param name="OutputsFileContent">Content of the outputs file, or null when the code wrote none.</param>
/// <param name="DurationMs">How long the run took.</param>
public sealed record RunOutcome(int ExitCode, string OutputsFileContent, long DurationMs);

/// <summary>
/// Receives the output of a run, line by line.
/// </summary>
/// <param name="line">The line, without its line break.</param>
/// <param name="isError">Whether it was written to standard error.</param>
public delegate void OutputLineHandler(string line, bool isError);

/// <summary>
/// Receives messages of the runner itself, such as pulling an image.
/// </summary>
public delegate void RunnerLogHandler(string message);
