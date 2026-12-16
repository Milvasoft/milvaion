using System.Diagnostics;
using Microsoft.Extensions.Options;
using Milvaion.Operator.Reconciliation;
using Milvaion.Operator.Resources;

namespace Milvaion.Operator.Appliers;

/// <summary>
/// Output of a finished process.
/// </summary>
public sealed record ProcessResult(int ExitCode, string StandardOutput, string StandardError);

/// <summary>
/// Runs a process with text on standard input.
/// </summary>
public interface IProcessRunner
{
    /// <summary>Runs it to the end, or kills it after the timeout and throws <see cref="TimeoutException"/>.</summary>
    Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, string standardInput, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <summary>
/// Applies jobs and workflows with the milvaion CLI, so the operator plans and applies exactly like
/// <c>milvaion apply</c>: jobs and workflows matched by name, workflow steps by key and their jobs by name, the conflict
/// checks for workflows edited in the dashboard, and the replacement of jobs whose worker changed.
/// </summary>
/// <remarks>
/// Each resource is applied on its own with <c>--prune --managed-tag k8s:&lt;namespace&gt;/&lt;name&gt;</c>. The tag is
/// unique to the resource, so renaming the item (the <c>milvaion.com/name</c> annotation) deletes the old one, and an
/// empty document with the same flags deletes what the resource created.
/// </remarks>
public sealed class CliApplier(IProcessRunner runner, IOptions<OperatorOptions> options) : IMilvaionApplier
{
    private readonly OperatorOptions _options = options.Value;

    /// <inheritdoc/>
    public string Render(MilvaionResource resource)
    {
        var flags = $"allowReplace={resource.Flag(ResourceKinds.AllowReplaceAnnotation)};force={resource.Flag(ResourceKinds.ForceAnnotation)}";

        return DocumentRenderer.Render(resource) + "\n#" + flags;
    }

    /// <inheritdoc/>
    public async Task<ApplyResult> ApplyAsync(MilvaionResource resource, CancellationToken cancellationToken)
    {
        var args = Arguments(resource, deleting: false);
        var output = await RunAsync(args, DocumentRenderer.Render(resource), cancellationToken);

        return new ApplyResult(Summarize(output.StandardOutput));
    }

    /// <inheritdoc/>
    public async Task DeleteAsync(MilvaionResource resource, CancellationToken cancellationToken)
        => await RunAsync(Arguments(resource, deleting: true), string.Empty, cancellationToken);

    /// <summary>
    /// The CLI arguments for applying the resource, or for deleting what it created (no document, pruned).
    /// </summary>
    public static List<string> Arguments(MilvaionResource resource, bool deleting)
    {
        List<string> args = ["apply", "-f", "-", "--prune", "--managed-tag", resource.ManagedTag];

        // The resource is going away: its workflow goes too, even when it was edited in the dashboard.
        if (deleting || resource.Flag(ResourceKinds.ForceAnnotation))
            args.Add("--force");

        if (!deleting && resource.Flag(ResourceKinds.AllowReplaceAnnotation))
            args.Add("--allow-replace");

        return args;
    }

    private async Task<ProcessResult> RunAsync(List<string> args, string input, CancellationToken cancellationToken)
    {
        var environment = new Dictionary<string, string>
        {
            ["MILVAION_URL"] = _options.MilvaionUrl,
            ["MILVAION_API_KEY"] = _options.ApiKey,
            ["MILVAION_PROJECT"] = _options.Project ?? string.Empty,
            // No saved login: the URL and key above are the only ones used.
            ["MILVAION_CONFIG"] = Path.Combine(Path.GetTempPath(), "milvaion-operator-no-config.yaml"),
        };

        ProcessResult result;

        try
        {
            result = await runner.RunAsync(_options.CliPath, args, environment, input, TimeSpan.FromSeconds(_options.CommandTimeoutSeconds), cancellationToken);
        }
        catch (TimeoutException)
        {
            throw new ApplyException($"milvaion apply did not finish in {_options.CommandTimeoutSeconds} seconds.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
        {
            throw new ApplyException($"Cannot run the milvaion CLI at '{_options.CliPath}': {ex.Message}", ex);
        }

        if (result.ExitCode != 0)
            throw new ApplyException(ErrorOf(result));

        return result;
    }

    /// <summary>
    /// The change lines of the CLI's output (created, updated, deleted, replaced), or its "No changes" line.
    /// </summary>
    public static string Summarize(string output)
    {
        var lines = Lines(output);
        var changes = lines.Where(l => l.Length > 2 && "+~-".Contains(l[0]) && l[1] == ' ').Select(l => l[2..].Trim()).ToList();

        if (changes.Count > 0)
            return string.Join("; ", changes.Take(5)) + (changes.Count > 5 ? $"; and {changes.Count - 5} more" : string.Empty);

        return lines.LastOrDefault() ?? "applied";
    }

    /// <summary>
    /// The error the CLI printed, with the plan lines before it when it refused to apply.
    /// </summary>
    public static string ErrorOf(ProcessResult result)
    {
        var errors = Lines(result.StandardError).Select(l => l.StartsWith("Error: ", StringComparison.Ordinal) ? l[7..] : l).ToList();
        var message = errors.Count > 0 ? string.Join(" ", errors.TakeLast(10)) : string.Join(" ", Lines(result.StandardOutput).TakeLast(10));

        return string.IsNullOrWhiteSpace(message) ? $"milvaion apply exited with code {result.ExitCode}." : message;
    }

    private static List<string> Lines(string text) => [.. (text ?? string.Empty).Split('\n').Select(l => l.TrimEnd('\r')).Where(l => !string.IsNullOrWhiteSpace(l))];
}

/// <summary>
/// Runs processes with <see cref="Process"/>.
/// </summary>
public sealed class ProcessRunner : IProcessRunner
{
    /// <inheritdoc/>
    public async Task<ProcessResult> RunAsync(string fileName, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string> environment, string standardInput, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };

        foreach (var a in arguments)
            info.ArgumentList.Add(a);

        foreach (var (key, value) in environment)
            info.Environment[key] = value;

        using var process = Process.Start(info) ?? throw new FileNotFoundException("The process did not start.", fileName);

        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.StandardInput.WriteAsync(standardInput.AsMemory(), cancellationToken);
        process.StandardInput.Close();

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);

        try
        {
            await process.WaitForExitAsync(timeoutSource.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);

            if (cancellationToken.IsCancellationRequested)
                throw;

            throw new TimeoutException();
        }

        return new ProcessResult(process.ExitCode, await stdout, await stderr);
    }
}
