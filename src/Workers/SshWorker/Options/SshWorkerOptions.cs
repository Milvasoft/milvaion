namespace SshWorker.Options;

/// <summary>
/// Configuration options for the SSH Worker.
/// </summary>
/// <remarks>
/// A job either names a connection defined here or, when <see cref="AllowInlineConnections"/> is on, gives the host and
/// credentials in its own job data (with <c>{{secret:name}}</c> references for passwords and keys, which the API resolves
/// when it sends the job). A named connection cannot be pointed at another host by job data.
/// </remarks>
public class SshWorkerOptions
{
    /// <summary>
    /// Configuration section key in appsettings.json.
    /// </summary>
    public const string SectionKey = "SshWorker";

    /// <summary>
    /// Named SSH connections jobs may use. The names are offered in the dashboard's job data form.
    /// </summary>
    public Dictionary<string, SshConnectionConfig> Connections { get; set; } = [];

    /// <summary>
    /// Whether job data may give its own host, user and credentials instead of a named connection. Default: true.
    /// Turn it off to limit jobs to the connections defined in this file.
    /// </summary>
    public bool AllowInlineConnections { get; set; } = true;

    /// <summary>
    /// Hosts that inline connections may reach, as names or <c>*</c> wildcards (<c>*.example.internal</c>, <c>10.0.4.*</c>).
    /// Empty: any host. Named connections are not checked against it.
    /// </summary>
    public List<string> AllowedHosts { get; set; } = [];

    /// <summary>
    /// Whether a connection without a known host key fingerprint is accepted. When false (the default) every connection
    /// must give <c>HostKeyFingerprint</c>, and a server whose key does not match is refused. Turning it on accepts any
    /// key from a connection without a fingerprint, which lets a machine in the middle read passwords and commands.
    /// A fingerprint that is given is always checked.
    /// </summary>
    public bool AllowUnknownHostKeys { get; set; }

    /// <summary>
    /// Seconds to wait for the connection and authentication. Default: 30.
    /// </summary>
    public int ConnectTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Seconds one command may run when job data does not set <c>CommandTimeoutSeconds</c>. Default: 600.
    /// </summary>
    public int DefaultCommandTimeoutSeconds { get; set; } = 600;

    /// <summary>
    /// Largest <c>CommandTimeoutSeconds</c> job data may ask for. 0 = no limit. Default: 0.
    /// </summary>
    public int MaxCommandTimeoutSeconds { get; set; }

    /// <summary>
    /// Most commands one job may run. Default: 100.
    /// </summary>
    public int MaxCommands { get; set; } = 100;

    /// <summary>
    /// Output lines written to the occurrence log per job; the rest are counted but not logged. Default: 1000.
    /// </summary>
    public int MaxLoggedLines { get; set; } = 1000;

    /// <summary>
    /// Characters of each command's standard output (and standard error) kept in the job result, from the end. Default: 8192.
    /// </summary>
    public int MaxResultOutputChars { get; set; } = 8192;

    /// <summary>
    /// Checks the options and returns what is wrong with them; an empty list means they are valid.
    /// </summary>
    public List<string> Validate()
    {
        var errors = new List<string>();

        if (ConnectTimeoutSeconds <= 0)
            errors.Add("SshWorker:ConnectTimeoutSeconds must be greater than 0.");

        if (DefaultCommandTimeoutSeconds <= 0)
            errors.Add("SshWorker:DefaultCommandTimeoutSeconds must be greater than 0.");

        if (MaxCommandTimeoutSeconds < 0)
            errors.Add("SshWorker:MaxCommandTimeoutSeconds cannot be negative.");

        if (MaxCommandTimeoutSeconds > 0 && DefaultCommandTimeoutSeconds > MaxCommandTimeoutSeconds)
            errors.Add("SshWorker:DefaultCommandTimeoutSeconds cannot be greater than MaxCommandTimeoutSeconds.");

        if (MaxCommands <= 0)
            errors.Add("SshWorker:MaxCommands must be greater than 0.");

        if (MaxLoggedLines < 0)
            errors.Add("SshWorker:MaxLoggedLines cannot be negative.");

        if (MaxResultOutputChars < 0)
            errors.Add("SshWorker:MaxResultOutputChars cannot be negative.");

        foreach (var (name, connection) in Connections ?? [])
        {
            if (connection == null)
            {
                errors.Add($"SshWorker:Connections:{name} is empty.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(connection.Host))
                errors.Add($"SshWorker:Connections:{name}:Host is required.");

            if (connection.Port is <= 0 or > 65535)
                errors.Add($"SshWorker:Connections:{name}:Port must be between 1 and 65535.");

            if (string.IsNullOrWhiteSpace(connection.Username))
                errors.Add($"SshWorker:Connections:{name}:Username is required.");

            if (string.IsNullOrEmpty(connection.Password) && string.IsNullOrEmpty(connection.PrivateKey) && string.IsNullOrEmpty(connection.PrivateKeyFile))
                errors.Add($"SshWorker:Connections:{name} needs a Password, a PrivateKey or a PrivateKeyFile.");

            if (string.IsNullOrWhiteSpace(connection.HostKeyFingerprint) && !AllowUnknownHostKeys)
                errors.Add($"SshWorker:Connections:{name}:HostKeyFingerprint is required while AllowUnknownHostKeys is false.");
        }

        return errors;
    }
}

/// <summary>
/// A named SSH connection.
/// </summary>
public class SshConnectionConfig
{
    /// <summary>
    /// Shown in the dashboard.
    /// </summary>
    public string Description { get; set; }

    /// <summary>
    /// Host name or IP address.
    /// </summary>
    public string Host { get; set; }

    /// <summary>
    /// Port. Default: 22.
    /// </summary>
    public int Port { get; set; } = 22;

    /// <summary>
    /// User name.
    /// </summary>
    public string Username { get; set; }

    /// <summary>
    /// Password. Supply it from an environment variable or a mounted secret (<c>SshWorker__Connections__name__Password</c>),
    /// never in a committed file.
    /// </summary>
    public string Password { get; set; }

    /// <summary>
    /// Private key in OpenSSH or PEM format.
    /// </summary>
    public string PrivateKey { get; set; }

    /// <summary>
    /// Path of a private key file on the worker, for example a mounted Kubernetes secret.
    /// </summary>
    public string PrivateKeyFile { get; set; }

    /// <summary>
    /// Passphrase of the private key, if it has one.
    /// </summary>
    public string PrivateKeyPassphrase { get; set; }

    /// <summary>
    /// Expected host key fingerprint: <c>SHA256:base64</c> as printed by <c>ssh-keygen -lf</c>, or MD5 as <c>aa:bb:...</c>.
    /// </summary>
    public string HostKeyFingerprint { get; set; }
}
