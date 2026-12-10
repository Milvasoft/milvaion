using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using SshWorker.Jobs;
using SshWorker.Options;
using System.Text.RegularExpressions;

namespace SshWorker.Services;

/// <summary>
/// Where and how to connect, after the job data and the worker's connections were combined.
/// </summary>
public sealed record SshTarget(string Host,
                               int Port,
                               string Username,
                               string Password,
                               string PrivateKey,
                               string PrivateKeyFile,
                               string PrivateKeyPassphrase,
                               string HostKeyFingerprint,
                               string ConnectionName);

/// <summary>
/// Decides which host and credentials a job uses and whether it may.
/// </summary>
public static class SshTargetResolver
{
    /// <summary>
    /// Resolves the target of a job.
    /// </summary>
    /// <exception cref="PermanentJobException">The job data names an unknown connection, mixes a connection with its own host
    /// or credentials, lacks something required, or is not allowed by the worker's options.</exception>
    public static SshTarget Resolve(SshCommandJobData data, SshWorkerOptions options)
    {
        if (!string.IsNullOrWhiteSpace(data.Connection))
        {
            var match = (options.Connections ?? []).FirstOrDefault(c => string.Equals(c.Key, data.Connection.Trim(), StringComparison.OrdinalIgnoreCase));

            if (match.Value == null)
                throw new PermanentJobException($"SSH connection '{data.Connection}' is not configured. Available: {string.Join(", ", (options.Connections ?? []).Keys)}");

            // A named connection carries its own credentials; letting job data change the host would send them elsewhere.
            if (!string.IsNullOrWhiteSpace(data.Host) || !string.IsNullOrWhiteSpace(data.Username) || !string.IsNullOrEmpty(data.Password)
                || !string.IsNullOrEmpty(data.PrivateKey) || !string.IsNullOrEmpty(data.PrivateKeyPassphrase) || !string.IsNullOrWhiteSpace(data.HostKeyFingerprint))
                throw new PermanentJobException($"Job data selects connection '{match.Key}' and also gives a host, user, credential or fingerprint. Use one or the other.");

            var c = match.Value;

            return new SshTarget(c.Host.Trim(), c.Port, c.Username, c.Password, c.PrivateKey, c.PrivateKeyFile, c.PrivateKeyPassphrase, c.HostKeyFingerprint, match.Key);
        }

        if (!options.AllowInlineConnections)
            throw new PermanentJobException("This worker only allows configured connections (SshWorker:AllowInlineConnections is false). Select a connection.");

        if (string.IsNullOrWhiteSpace(data.Host))
            throw new PermanentJobException("Host is required when no connection is selected.");

        if (data.Port is <= 0 or > 65535)
            throw new PermanentJobException($"Port {data.Port} is not valid.");

        if (string.IsNullOrWhiteSpace(data.Username))
            throw new PermanentJobException("Username is required when no connection is selected.");

        if (string.IsNullOrEmpty(data.Password) && string.IsNullOrEmpty(data.PrivateKey))
            throw new PermanentJobException("A password or a private key is required.");

        var host = data.Host.Trim();

        if (!IsHostAllowed(host, options.AllowedHosts))
            throw new PermanentJobException($"Host '{host}' is not in SshWorker:AllowedHosts.");

        return new SshTarget(host, data.Port, data.Username, data.Password, data.PrivateKey, null, data.PrivateKeyPassphrase, data.HostKeyFingerprint, null);
    }

    /// <summary>
    /// Checks that a connection without a fingerprint is allowed.
    /// </summary>
    public static void EnsureHostKeyPolicy(SshTarget target, SshWorkerOptions options)
    {
        if (string.IsNullOrWhiteSpace(target.HostKeyFingerprint) && !options.AllowUnknownHostKeys)
            throw new PermanentJobException("HostKeyFingerprint is required: this worker does not accept unknown host keys (SshWorker:AllowUnknownHostKeys is false). "
                                            + "Get it with: ssh-keyscan -p <port> <host> | ssh-keygen -lf -");
    }

    /// <summary>
    /// Whether <paramref name="host"/> matches one of <paramref name="patterns"/> (<c>*</c> wildcards, case-insensitive).
    /// An empty list allows every host.
    /// </summary>
    public static bool IsHostAllowed(string host, IEnumerable<string> patterns)
    {
        var list = patterns?.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() ?? [];

        if (list.Count == 0)
            return true;

        return list.Any(p => Regex.IsMatch(host, "^" + Regex.Escape(p.Trim()).Replace("\\*", "[^/]*") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
    }

    /// <summary>
    /// Timeout of one command: the job's, else the worker's default, capped by the worker's maximum.
    /// </summary>
    public static int GetCommandTimeoutSeconds(int requested, SshWorkerOptions options)
    {
        var timeout = requested > 0 ? requested : options.DefaultCommandTimeoutSeconds;

        if (options.MaxCommandTimeoutSeconds > 0 && timeout > options.MaxCommandTimeoutSeconds)
            timeout = options.MaxCommandTimeoutSeconds;

        return timeout;
    }
}
