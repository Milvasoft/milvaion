using Milvasoft.Fulow.Sdk.Worker.Exceptions;
using ScriptWorker.Options;
using ScriptWorker.Services;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace ScriptWorker.Runners;

/// <summary>
/// Runs a script directly on the worker's machine, in a working folder of its own that is deleted afterwards. Steps
/// are started without a shell, except the job's command lines, which run through the configured shell.
/// </summary>
public class ProcessScriptRunner
{
    /// <summary>
    /// Creates the working folder of a run.
    /// </summary>
    public static string CreateWorkDir(ScriptWorkerOptions options, Guid occurrenceId)
    {
        var path = Path.Combine(options.GetWorkRoot(), $"{occurrenceId:N}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);

        return path;
    }

    /// <summary>
    /// Deletes the working folder of a run, ignoring files still locked.
    /// </summary>
    public static void DeleteWorkDir(string path, RunnerLogHandler log)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"Could not delete the working folder: {ex.Message}");
        }
    }

    /// <summary>
    /// Runs <paramref name="plan"/>, whose work folder must exist.
    /// </summary>
    public async Task<RunOutcome> RunAsync(ScriptPlan plan,
                                           ProcessRunnerOptions options,
                                           int maxOutputsFileBytes,
                                           OutputLineHandler onLine,
                                           RunnerLogHandler log,
                                           CancellationToken cancellationToken)
    {
        foreach (var (relative, content) in plan.Files)
        {
            var path = plan.PathOf(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, content, new UTF8Encoding(false), cancellationToken);
        }

        var stopwatch = Stopwatch.StartNew();
        var exitCode = 0;

        foreach (var step in plan.Steps)
        {
            string fileName;
            IEnumerable<string> arguments;

            if (step.IsShellLine)
            {
                fileName = options.ShellFileName;
                arguments = [.. options.ShellArguments ?? [], step.ShellLine];
            }
            else if (step.Tool.StartsWith("./", StringComparison.Ordinal))
            {
                // What an earlier step built, in the working folder; Windows compilers name it .exe.
                fileName = plan.PathOf(step.Tool[2..]);

                if (!File.Exists(fileName) && File.Exists(fileName + ".exe"))
                    fileName += ".exe";

                arguments = step.Arguments;
            }
            else
            {
                if (options.Executables == null || !options.Executables.TryGetValue(step.Tool, out fileName) || string.IsNullOrWhiteSpace(fileName))
                    throw new PermanentJobException($"No program is configured for '{step.Tool}' (Script:Process:Executables:{step.Tool}).");

                arguments = step.Arguments;
            }

            exitCode = await RunStepAsync(fileName, arguments, plan, options, onLine, cancellationToken);

            if (exitCode != 0)
                break;
        }

        stopwatch.Stop();

        string outputs = null;

        if (File.Exists(plan.OutputsFile))
        {
            var length = new FileInfo(plan.OutputsFile).Length;

            if (maxOutputsFileBytes > 0 && length > maxOutputsFileBytes)
                log($"The outputs file was not read: it takes {length} bytes, more than the limit of {maxOutputsFileBytes}.");
            else
                outputs = await File.ReadAllTextAsync(plan.OutputsFile, Encoding.UTF8, cancellationToken);
        }

        return new RunOutcome(exitCode, outputs, stopwatch.ElapsedMilliseconds);
    }

    /// <summary>
    /// Removes the inherited variables that match one of <paramref name="deniedVariables"/> (names or <c>*</c> wildcards, case-insensitive).
    /// </summary>
    public static void RemoveDeniedVariables(IDictionary<string, string> environment, IReadOnlyCollection<string> deniedVariables)
    {
        if (deniedVariables is not { Count: > 0 })
            return;

        var patterns = deniedVariables.Where(p => !string.IsNullOrWhiteSpace(p))
                                      .Select(p => new Regex("^" + Regex.Escape(p.Trim()).Replace(@"\*", ".*") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                                      .ToList();

        foreach (var name in environment.Keys.ToList())
        {
            if (patterns.Exists(p => p.IsMatch(name)))
                environment.Remove(name);
        }
    }

    private static async Task<int> RunStepAsync(string fileName,
                                                IEnumerable<string> arguments,
                                                ScriptPlan plan,
                                                ProcessRunnerOptions options,
                                                OutputLineHandler onLine,
                                                CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = plan.WorkDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };

        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        if (options.InheritEnvironment)
        {
            RemoveDeniedVariables(startInfo.Environment, options.InheritedVariableDenyList);
        }
        else
        {
            var keep = new HashSet<string>(options.PassThroughVariables ?? [], StringComparer.OrdinalIgnoreCase);

            foreach (var name in startInfo.Environment.Keys.ToList())
            {
                if (!keep.Contains(name))
                    startInfo.Environment.Remove(name);
            }
        }

        foreach (var (key, value) in plan.Environment)
            startInfo.Environment[key] = value;

        using var process = new Process { StartInfo = startInfo };

        try
        {
            if (!process.Start())
                throw new PermanentJobException($"Could not start '{fileName}'.");
        }
        catch (Win32Exception ex)
        {
            throw new PermanentJobException($"Could not start '{fileName}': {ex.Message}", ex);
        }

        process.StandardInput.Close();

        var readOutput = PumpAsync(process.StandardOutput, line => onLine(line, false));
        var readError = PumpAsync(process.StandardError, line => onLine(line, true));

        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // Already exited.
            }

            await process.WaitForExitAsync(CancellationToken.None);
            await Task.WhenAll(readOutput, readError);

            throw;
        }

        await Task.WhenAll(readOutput, readError);

        return process.ExitCode;
    }

    private static async Task PumpAsync(StreamReader reader, Action<string> onLine)
    {
        while (await reader.ReadLineAsync() is { } line)
            onLine(line);
    }
}
