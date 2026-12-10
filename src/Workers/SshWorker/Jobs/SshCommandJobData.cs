using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;

namespace SshWorker.Jobs;

/// <summary>
/// Job data for running commands on a remote host over SSH.
/// </summary>
/// <remarks>
/// Either <see cref="Connection"/> names a connection configured on the worker, or <see cref="Host"/>, <see cref="Username"/>
/// and a password or private key are given here. Credentials in job data should be secret references such as
/// <c>{{secret:deploy-key}}</c>: the API replaces them with the value only in the message it sends to the worker.
/// </remarks>
public class SshCommandJobData
{
    /// <summary>
    /// Configuration key for dynamic enum values (connection names).
    /// </summary>
    public const string ConnectionsConfigKey = "SshWorker:Connections";

    /// <summary>
    /// Name of a connection configured in the worker's SshWorker:Connections section.
    /// </summary>
    [Description("Connection configured on the worker. Leave empty to give host and credentials below instead.")]
    [DynamicEnum(ConnectionsConfigKey)]
    public string Connection { get; set; }

    /// <summary>
    /// Host name or IP address. Only used without <see cref="Connection"/>.
    /// </summary>
    [Description("Host name or IP address (when no connection is selected)")]
    public string Host { get; set; }

    /// <summary>
    /// SSH port. Only used without <see cref="Connection"/>.
    /// </summary>
    [DefaultValue(22)]
    [Description("SSH port (when no connection is selected)")]
    public int Port { get; set; } = 22;

    /// <summary>
    /// User name. Only used without <see cref="Connection"/>.
    /// </summary>
    [Description("User name (when no connection is selected)")]
    public string Username { get; set; }

    /// <summary>
    /// Password. Use a secret reference.
    /// </summary>
    [Description("Password. Use a secret reference, e.g. {{secret:ssh-password}}")]
    public string Password { get; set; }

    /// <summary>
    /// Private key in OpenSSH or PEM format. Use a secret reference.
    /// </summary>
    [Description("Private key (OpenSSH or PEM text). Use a secret reference, e.g. {{secret:deploy-key}}")]
    public string PrivateKey { get; set; }

    /// <summary>
    /// Passphrase of the private key. Use a secret reference.
    /// </summary>
    [Description("Passphrase of the private key, if it has one. Use a secret reference.")]
    public string PrivateKeyPassphrase { get; set; }

    /// <summary>
    /// Expected host key fingerprint, <c>SHA256:...</c> (from <c>ssh-keygen -lf</c> or <c>ssh-keyscan host | ssh-keygen -lf -</c>) or MD5 <c>aa:bb:...</c>.
    /// </summary>
    [Description("Expected host key fingerprint, e.g. SHA256:AbC... (ssh-keyscan host | ssh-keygen -lf -). Required unless the worker allows unknown host keys.")]
    public string HostKeyFingerprint { get; set; }

    /// <summary>
    /// Commands to run, in order, each in its own session.
    /// </summary>
    [Required]
    [Description("Commands to run in order. Each runs in its own session through the remote user's shell.")]
    public List<string> Commands { get; set; } = [];

    /// <summary>
    /// Stop at the first command that exits with a failure code; the rest are skipped.
    /// </summary>
    [DefaultValue(true)]
    [Description("Stop at the first command that fails; the remaining commands are skipped")]
    public bool StopOnFirstFailure { get; set; } = true;

    /// <summary>
    /// Fail the job when a command exits with a code other than 0. When false the job completes and the result holds the codes.
    /// </summary>
    [DefaultValue(true)]
    [Description("Fail the job when a command exits with a non-zero code. When off, the exit codes are only reported in the result.")]
    public bool FailOnNonZeroExitCode { get; set; } = true;

    /// <summary>
    /// Exit codes that mean retrying will not help: the job fails without retries. Other failure codes are retried.
    /// </summary>
    [Description("Exit codes that should not be retried (the job fails at once). Other non-zero codes are retried.")]
    public List<int> PermanentFailureExitCodes { get; set; } = [];

    /// <summary>
    /// Environment variables exported before each command. Names must be letters, digits and underscores.
    /// </summary>
    [Description("Environment variables exported before each command (POSIX shell), e.g. { \"APP_ENV\": \"prod\" }")]
    public Dictionary<string, string> Environment { get; set; }

    /// <summary>
    /// Directory each command starts in.
    /// </summary>
    [Description("Directory each command starts in (optional)")]
    public string WorkingDirectory { get; set; }

    /// <summary>
    /// Seconds one command may run. 0 = the worker's default.
    /// </summary>
    [DefaultValue(0)]
    [Description("Seconds one command may run (0 = worker default)")]
    public int CommandTimeoutSeconds { get; set; }
}

/// <summary>
/// Result of an SSH command job.
/// </summary>
public class SshCommandResult
{
    /// <summary>
    /// Host the commands ran on.
    /// </summary>
    public string Host { get; set; }

    /// <summary>
    /// Whether every command that ran exited with 0.
    /// </summary>
    public bool Success { get; set; }

    /// <summary>
    /// Exit code of the last command that ran.
    /// </summary>
    public int ExitCode { get; set; }

    /// <summary>
    /// Commands that were not run because an earlier one failed.
    /// </summary>
    public int SkippedCommands { get; set; }

    /// <summary>
    /// One entry per command that ran.
    /// </summary>
    public List<SshCommandRun> Commands { get; set; } = [];

    /// <summary>
    /// Total run time.
    /// </summary>
    public long DurationMs { get; set; }
}

/// <summary>
/// Outcome of one command.
/// </summary>
public class SshCommandRun
{
    /// <summary>
    /// Position of the command in the job data, from 0.
    /// </summary>
    public int Index { get; set; }

    /// <summary>
    /// Exit code; -1 when the server reported none (for example the command was killed by a signal).
    /// </summary>
    public int ExitCode { get; set; }

    /// <summary>
    /// Signal that ended the command, if any.
    /// </summary>
    public string ExitSignal { get; set; }

    /// <summary>
    /// The end of the standard output.
    /// </summary>
    public string Output { get; set; }

    /// <summary>
    /// The end of the standard error.
    /// </summary>
    public string Error { get; set; }

    /// <summary>
    /// Whether <see cref="Output"/> or <see cref="Error"/> was cut to its last characters.
    /// </summary>
    public bool OutputTruncated { get; set; }

    /// <summary>
    /// Whether the command was stopped because it ran longer than its timeout.
    /// </summary>
    public bool TimedOut { get; set; }

    /// <summary>
    /// How long the command ran.
    /// </summary>
    public long DurationMs { get; set; }
}
