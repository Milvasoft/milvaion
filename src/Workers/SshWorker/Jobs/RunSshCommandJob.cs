using Microsoft.Extensions.Options;
using Milvasoft.Milvaion.Sdk.Worker.Abstractions;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using Renci.SshNet;
using Renci.SshNet.Common;
using SshWorker.Options;
using SshWorker.Services;
using System.Diagnostics;
using System.Text;

namespace SshWorker.Jobs;

/// <summary>
/// Runs commands on a remote host over SSH, in order. Output lines go to the occurrence log; exit codes decide the outcome.
/// </summary>
public class RunSshCommandJob(IOptions<SshWorkerOptions> options) : IAsyncJobWithResult<SshCommandJobData, SshCommandResult>
{
    private readonly SshWorkerOptions _options = options.Value;

    public async Task<SshCommandResult> ExecuteAsync(IJobContext context)
    {
        var data = context.GetData<SshCommandJobData>() ?? throw new PermanentJobException("SshCommandJobData is required but was null");

        var commands = data.Commands?.Where(c => !string.IsNullOrWhiteSpace(c)).ToList() ?? [];

        if (commands.Count == 0)
            throw new PermanentJobException("At least one command is required.");

        if (commands.Count > _options.MaxCommands)
            throw new PermanentJobException($"The job has {commands.Count} commands; this worker runs at most {_options.MaxCommands} (SshWorker:MaxCommands).");

        var target = SshTargetResolver.Resolve(data, _options);

        SshTargetResolver.EnsureHostKeyPolicy(target, _options);

        // Validates variable names before anything connects
        _ = SshCommandScript.Build("true", data.Environment, data.WorkingDirectory);

        var timeoutSeconds = SshTargetResolver.GetCommandTimeoutSeconds(data.CommandTimeoutSeconds, _options);
        var total = Stopwatch.StartNew();

        context.LogInformation($"Connecting to {target.Username}@{target.Host}:{target.Port}{(target.ConnectionName != null ? $" (connection '{target.ConnectionName}')" : "")}");

        using var client = await ConnectAsync(target, context);

        context.LogInformation($"Connected. Running {commands.Count} command(s), timeout {timeoutSeconds} s each.");

        var result = new SshCommandResult { Host = target.Host, Success = true };
        var logged = 0;
        var skippedLines = 0;
        var gate = new Lock();

        void OnLine(string line, bool isError)
        {
            lock (gate)
            {
                if (logged >= _options.MaxLoggedLines)
                {
                    skippedLines++;
                    return;
                }

                logged++;
            }

            if (isError)
                context.LogWarning(line, new Dictionary<string, object> { ["Stream"] = "stderr" });
            else
                context.LogInformation(line);
        }

        for (var i = 0; i < commands.Count; i++)
        {
            // Command text can carry resolved secrets, so only its position is logged
            context.LogInformation($"Command {i + 1}/{commands.Count} started");

            var run = await RunCommandAsync(client, i, SshCommandScript.Build(commands[i], data.Environment, data.WorkingDirectory), timeoutSeconds, OnLine, context.CancellationToken);

            result.Commands.Add(run.Run);
            result.ExitCode = run.Run.ExitCode;

            if (run.TimedOut)
            {
                context.LogError($"Command {i + 1}/{commands.Count} timed out after {timeoutSeconds} s");
            }
            else
            {
                context.LogInformation($"Command {i + 1}/{commands.Count} exited with code {run.Run.ExitCode}{(run.Run.ExitSignal != null ? $" (signal {run.Run.ExitSignal})" : "")} after {run.Run.DurationMs} ms");
            }

            if (run.Run.ExitCode != 0 || run.TimedOut)
            {
                result.Success = false;

                if (data.StopOnFirstFailure)
                {
                    result.SkippedCommands = commands.Count - i - 1;

                    if (result.SkippedCommands > 0)
                        context.LogWarning($"Skipping the remaining {result.SkippedCommands} command(s)");

                    break;
                }
            }
        }

        if (skippedLines > 0)
            context.LogWarning($"{skippedLines} more output line(s) were not logged (SshWorker:MaxLoggedLines is {_options.MaxLoggedLines}).");

        result.DurationMs = total.ElapsedMilliseconds;

        client.Disconnect();

        if (result.Success || !data.FailOnNonZeroExitCode)
            return result;

        var failed = result.Commands.First(c => c.ExitCode != 0 || c.TimedOut);
        var message = failed.TimedOut
            ? $"Command {failed.Index + 1} on {target.Host} timed out after {timeoutSeconds} s."
            : $"Command {failed.Index + 1} on {target.Host} exited with code {failed.ExitCode}.";

        if (!string.IsNullOrWhiteSpace(failed.Error))
            message += $" Error output:\n{failed.Error}";

        if (!failed.TimedOut && data.PermanentFailureExitCodes?.Contains(failed.ExitCode) == true)
            throw new PermanentJobException(message);

        throw new SshCommandFailedException(message, failed.ExitCode);
    }

    private async Task<SshClient> ConnectAsync(SshTarget target, IJobContext context)
    {
        var connectionInfo = new ConnectionInfo(target.Host, target.Port, target.Username, [.. CreateAuthenticationMethods(target)])
        {
            Timeout = TimeSpan.FromSeconds(_options.ConnectTimeoutSeconds),
        };

        var client = new SshClient(connectionInfo);
        string receivedFingerprint = null;
        var rejected = false;

        client.HostKeyReceived += (_, e) =>
        {
            receivedFingerprint = HostKeyVerifier.Format(e.FingerPrintSHA256);

            e.CanTrust = string.IsNullOrWhiteSpace(target.HostKeyFingerprint)
                ? _options.AllowUnknownHostKeys
                : HostKeyVerifier.Matches(target.HostKeyFingerprint, e.FingerPrintSHA256, e.FingerPrint);

            rejected = !e.CanTrust;
        };

        using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        connectTimeout.CancelAfter(TimeSpan.FromSeconds(_options.ConnectTimeoutSeconds));

        try
        {
            await client.ConnectAsync(connectTimeout.Token);
        }
        catch (Exception ex)
        {
            client.Dispose();

            if (rejected)
                throw new PermanentJobException($"Host key of {target.Host} ({receivedFingerprint}) does not match the expected fingerprint. The connection was refused.", ex);

            if (ex is SshAuthenticationException)
                throw new PermanentJobException($"Authentication of '{target.Username}' on {target.Host} failed: {ex.Message}", ex);

            if (ex is SshPassPhraseNullOrEmptyException or InvalidOperationException && ex.Message.Contains("key", StringComparison.OrdinalIgnoreCase))
                throw new PermanentJobException($"The private key could not be read: {ex.Message}", ex);

            if (ex is OperationCanceledException && !context.CancellationToken.IsCancellationRequested)
                throw new TimeoutException($"Connecting to {target.Host}:{target.Port} timed out after {_options.ConnectTimeoutSeconds} s.", ex);

            throw;
        }

        if (string.IsNullOrWhiteSpace(target.HostKeyFingerprint))
            context.LogWarning($"Host key of {target.Host} was accepted without a check ({receivedFingerprint}). Set HostKeyFingerprint to this value to pin it.");

        return client;
    }

    private static IEnumerable<AuthenticationMethod> CreateAuthenticationMethods(SshTarget target)
    {
        PrivateKeyFile keyFile = null;

        try
        {
            if (!string.IsNullOrEmpty(target.PrivateKey))
            {
                // Keys pasted into JSON often arrive with literal "\n" instead of line breaks
                var keyText = target.PrivateKey.Contains('\n') ? target.PrivateKey : target.PrivateKey.Replace("\\n", "\n");

                keyFile = new PrivateKeyFile(new MemoryStream(Encoding.UTF8.GetBytes(keyText.Trim() + "\n")), NullIfEmpty(target.PrivateKeyPassphrase));
            }
            else if (!string.IsNullOrEmpty(target.PrivateKeyFile))
            {
                keyFile = new PrivateKeyFile(target.PrivateKeyFile, NullIfEmpty(target.PrivateKeyPassphrase));
            }
        }
        catch (Exception ex) when (ex is SshException or InvalidOperationException or ArgumentException or IOException)
        {
            throw new PermanentJobException($"The private key could not be read: {ex.Message}", ex);
        }

        if (keyFile != null)
            yield return new PrivateKeyAuthenticationMethod(target.Username, keyFile);

        if (!string.IsNullOrEmpty(target.Password))
        {
            yield return new PasswordAuthenticationMethod(target.Username, target.Password);

            var keyboard = new KeyboardInteractiveAuthenticationMethod(target.Username);

            keyboard.AuthenticationPrompt += (_, e) =>
            {
                foreach (var prompt in e.Prompts)
                {
                    if (prompt.Request.Contains("password", StringComparison.OrdinalIgnoreCase))
                        prompt.Response = target.Password;
                }
            };

            yield return keyboard;
        }
    }

    private static string NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;

    private async Task<(SshCommandRun Run, bool TimedOut)> RunCommandAsync(SshClient client,
                                                                          int index,
                                                                          string commandText,
                                                                          int timeoutSeconds,
                                                                          Action<string, bool> onLine,
                                                                          CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var stdout = new OutputTail(_options.MaxResultOutputChars);
        var stderr = new OutputTail(_options.MaxResultOutputChars);
        var timedOut = false;

        using var command = client.CreateCommand(commandText, Encoding.UTF8);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));

        var execution = command.ExecuteAsync(timeout.Token);

        var readOut = PumpAsync(command.OutputStream, line => { stdout.AppendLine(line); onLine(line, false); });
        var readErr = PumpAsync(command.ExtendedOutputStream, line => { stderr.AppendLine(line); onLine(line, true); });

        try
        {
            await execution;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            timedOut = true;
        }

        // The streams end when the channel closes; the wait only guards against a server that never closes it
        await Task.WhenAll(readOut, readErr).WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);

        cancellationToken.ThrowIfCancellationRequested();

        return (new SshCommandRun
        {
            Index = index,
            ExitCode = timedOut ? -1 : command.ExitStatus ?? -1,
            ExitSignal = command.ExitSignal,
            Output = stdout.ToString(),
            Error = stderr.ToString(),
            OutputTruncated = stdout.Truncated || stderr.Truncated,
            TimedOut = timedOut,
            DurationMs = watch.ElapsedMilliseconds,
        }, timedOut);
    }

    private static async Task PumpAsync(Stream stream, Action<string> onLine)
    {
        if (stream == null)
            return;

        try
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);

            while (await reader.ReadLineAsync() is { } line)
                onLine(line);
        }
        catch (ObjectDisposedException)
        {
            // The command was disposed after a timeout; what was read is kept
        }
    }
}

/// <summary>
/// A command exited with a failure code that is not listed as permanent; the job is retried.
/// </summary>
public class SshCommandFailedException(string message, int exitCode) : Exception(message)
{
    /// <summary>
    /// Exit code of the command, -1 when it timed out or had none.
    /// </summary>
    public int ExitCode { get; } = exitCode;
}
