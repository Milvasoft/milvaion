using FileTransferWorker.Jobs;
using FileTransferWorker.Options;
using Milvasoft.Milvaion.Sdk.Worker.Exceptions;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace FileTransferWorker.Services;

/// <summary>
/// An endpoint after the job data and the worker's connections were combined.
/// </summary>
public sealed record EndpointTarget
{
    /// <summary>Protocol.</summary>
    public FileProtocol Protocol { get; init; }

    /// <summary>Host.</summary>
    public string Host { get; init; }

    /// <summary>Port, with the protocol's default filled in.</summary>
    public int Port { get; init; }

    /// <summary>User name.</summary>
    public string Username { get; init; }

    /// <summary>Password.</summary>
    public string Password { get; init; }

    /// <summary>SFTP private key text.</summary>
    public string PrivateKey { get; init; }

    /// <summary>SFTP private key file on the worker.</summary>
    public string PrivateKeyFile { get; init; }

    /// <summary>Private key passphrase.</summary>
    public string PrivateKeyPassphrase { get; init; }

    /// <summary>SFTP host key fingerprint.</summary>
    public string HostKeyFingerprint { get; init; }

    /// <summary>FTPS certificate fingerprint.</summary>
    public string CertificateFingerprint { get; init; }

    /// <summary>SMB share.</summary>
    public string Share { get; init; }

    /// <summary>SMB domain.</summary>
    public string Domain { get; init; }

    /// <summary>Base path; null or empty means the login folder or share root.</summary>
    public string BasePath { get; init; }

    /// <summary>Named connection, if one was used.</summary>
    public string ConnectionName { get; init; }

    /// <summary>
    /// Where the endpoint is, for logs and results; never holds credentials.
    /// </summary>
    public string Describe()
    {
        if (Protocol == FileProtocol.Local)
            return "workspace";

        var scheme = Protocol switch
        {
            FileProtocol.Sftp => "sftp",
            FileProtocol.Ftp => "ftp",
            FileProtocol.Ftps => "ftpes",
            FileProtocol.FtpsImplicit => "ftps",
            FileProtocol.Smb => "smb",
            _ => Protocol.ToString().ToLowerInvariant()
        };

        var user = string.IsNullOrEmpty(Username) ? "" : Username + "@";
        var share = Protocol == FileProtocol.Smb ? "/" + Share : "";
        var basePath = string.IsNullOrWhiteSpace(BasePath) ? "" : "/" + BasePath.TrimStart('/');

        return $"{scheme}://{user}{Host}:{Port}{share}{(basePath == "/" ? "" : basePath)}";
    }
}

/// <summary>
/// Decides which endpoint a job uses and whether it may.
/// </summary>
public static class EndpointResolver
{
    /// <summary>
    /// The workspace endpoint.
    /// </summary>
    public static readonly EndpointTarget Workspace = new() { Protocol = FileProtocol.Local };

    /// <summary>
    /// Resolves job data endpoint settings. Null settings mean the workspace.
    /// </summary>
    /// <exception cref="PermanentJobException">Unknown connection, a connection mixed with its own host or credentials,
    /// something required missing, or not allowed by the worker's options.</exception>
    public static EndpointTarget Resolve(EndpointSettings settings, FileTransferWorkerOptions options)
    {
        if (settings == null)
            return Workspace;

        if (!string.IsNullOrWhiteSpace(settings.Connection))
        {
            var match = (options.Connections ?? []).FirstOrDefault(c => string.Equals(c.Key, settings.Connection.Trim(), StringComparison.OrdinalIgnoreCase));

            if (match.Value == null)
                throw new PermanentJobException($"Connection '{settings.Connection}' is not configured. Available: {string.Join(", ", (options.Connections ?? []).Keys)}");

            // A named connection carries its own credentials; letting job data change where they go would leak them.
            if (!string.IsNullOrWhiteSpace(settings.Host) || !string.IsNullOrWhiteSpace(settings.Username) || !string.IsNullOrEmpty(settings.Password)
                || !string.IsNullOrEmpty(settings.PrivateKey) || !string.IsNullOrEmpty(settings.PrivateKeyPassphrase) || settings.Port != 0
                || !string.IsNullOrWhiteSpace(settings.HostKeyFingerprint) || !string.IsNullOrWhiteSpace(settings.CertificateFingerprint)
                || !string.IsNullOrWhiteSpace(settings.Share) || !string.IsNullOrWhiteSpace(settings.Domain))
                throw new PermanentJobException($"Endpoint selects connection '{match.Key}' and also gives a host, port, user, credential, fingerprint, share or domain. Use one or the other.");

            var c = match.Value;

            return new EndpointTarget
            {
                Protocol = c.Protocol,
                Host = c.Host?.Trim(),
                Port = DefaultPort(c.Protocol, c.Port),
                Username = c.Username,
                Password = c.Password,
                PrivateKey = c.PrivateKey,
                PrivateKeyFile = c.PrivateKeyFile,
                PrivateKeyPassphrase = c.PrivateKeyPassphrase,
                HostKeyFingerprint = c.HostKeyFingerprint,
                CertificateFingerprint = c.CertificateFingerprint,
                Share = c.Share,
                Domain = c.Domain,
                // The job may only narrow the connection's base path
                BasePath = CombineBasePaths(c.BasePath, settings.BasePath),
                ConnectionName = match.Key,
            };
        }

        if (settings.Protocol == FileProtocol.Local)
        {
            if (!string.IsNullOrWhiteSpace(settings.Host))
                throw new PermanentJobException("Protocol Local is the workspace; it takes no host.");

            return Workspace;
        }

        if (!options.AllowInlineConnections)
            throw new PermanentJobException("This worker only allows configured connections (FileTransferWorker:AllowInlineConnections is false). Select a connection.");

        if (string.IsNullOrWhiteSpace(settings.Host))
            throw new PermanentJobException("Host is required when no connection is selected.");

        if (settings.Port is < 0 or > 65535)
            throw new PermanentJobException($"Port {settings.Port} is not valid.");

        var host = settings.Host.Trim();

        if (!IsHostAllowed(host, options.AllowedHosts))
            throw new PermanentJobException($"Host '{host}' is not in FileTransferWorker:AllowedHosts.");

        switch (settings.Protocol)
        {
            case FileProtocol.Sftp:
                if (string.IsNullOrWhiteSpace(settings.Username))
                    throw new PermanentJobException("Username is required for SFTP.");

                if (string.IsNullOrEmpty(settings.Password) && string.IsNullOrEmpty(settings.PrivateKey))
                    throw new PermanentJobException("A password or a private key is required for SFTP.");

                break;

            case FileProtocol.Smb:
                if (string.IsNullOrWhiteSpace(settings.Share))
                    throw new PermanentJobException("Share is required for SMB.");

                if (settings.Port is not 0 and not 445)
                    throw new PermanentJobException("SMB uses port 445.");

                break;
        }

        return new EndpointTarget
        {
            Protocol = settings.Protocol,
            Host = host,
            Port = DefaultPort(settings.Protocol, settings.Port),
            Username = settings.Username,
            Password = settings.Password,
            PrivateKey = settings.PrivateKey,
            PrivateKeyPassphrase = settings.PrivateKeyPassphrase,
            HostKeyFingerprint = settings.HostKeyFingerprint,
            CertificateFingerprint = settings.CertificateFingerprint,
            Share = settings.Share,
            Domain = settings.Domain,
            BasePath = NormalizeBasePath(settings.BasePath),
        };
    }

    /// <summary>
    /// Checks that an SFTP endpoint without a fingerprint is allowed.
    /// </summary>
    public static void EnsureHostKeyPolicy(EndpointTarget target, FileTransferWorkerOptions options)
    {
        if (target.Protocol == FileProtocol.Sftp && string.IsNullOrWhiteSpace(target.HostKeyFingerprint) && !options.AllowUnknownHostKeys)
            throw new PermanentJobException("HostKeyFingerprint is required for SFTP: this worker does not accept unknown host keys (FileTransferWorker:AllowUnknownHostKeys is false). "
                                            + "Get it with: ssh-keyscan -p <port> <host> | ssh-keygen -lf -");
    }

    /// <summary>
    /// The protocol's default port when <paramref name="port"/> is 0.
    /// </summary>
    public static int DefaultPort(FileProtocol protocol, int port) => port > 0 ? port : protocol switch
    {
        FileProtocol.Sftp => 22,
        FileProtocol.Ftp or FileProtocol.Ftps => 21,
        FileProtocol.FtpsImplicit => 990,
        FileProtocol.Smb => 445,
        _ => 0
    };

    /// <summary>
    /// Normalizes a base path. One that starts with <c>/</c> is absolute (<c>/data/in</c>); any other is below the login folder
    /// and stays relative (<c>data/in</c>). Empty gives null: the login folder itself.
    /// </summary>
    public static string NormalizeBasePath(string basePath)
    {
        if (string.IsNullOrWhiteSpace(basePath))
            return null;

        var normalized = RemotePath.Normalize(basePath);
        var trimmed = basePath.Trim();

        if (trimmed.StartsWith('/') || trimmed.StartsWith('\\'))
            return normalized;

        return normalized == "/" ? null : normalized.TrimStart('/');
    }

    /// <summary>
    /// Puts a job's base path below a connection's. The result never leaves the connection's base path.
    /// </summary>
    public static string CombineBasePaths(string connectionBasePath, string jobBasePath)
    {
        var connectionBase = NormalizeBasePath(connectionBasePath);

        if (string.IsNullOrWhiteSpace(jobBasePath))
            return connectionBase;

        var combined = RemotePath.Combine(connectionBase ?? "/", jobBasePath);

        if (connectionBase != null && connectionBase.StartsWith('/'))
            return combined;

        // Below the login folder, which is only known after connecting
        return combined == "/" ? connectionBase : combined.TrimStart('/');
    }

    /// <summary>
    /// The base path to use once the login folder (<paramref name="home"/>) is known.
    /// </summary>
    public static string GetEffectiveBasePath(string basePath, string home)
    {
        var homePath = string.IsNullOrWhiteSpace(home) ? "/" : RemotePath.Normalize(home);

        if (string.IsNullOrWhiteSpace(basePath))
            return homePath;

        return basePath.StartsWith('/') ? RemotePath.Normalize(basePath) : RemotePath.Combine(homePath, basePath);
    }

    /// <summary>
    /// Whether <paramref name="host"/> matches one of <paramref name="patterns"/> (<c>*</c> wildcards, case-insensitive). An empty list allows every host.
    /// </summary>
    public static bool IsHostAllowed(string host, IEnumerable<string> patterns)
    {
        var list = patterns?.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() ?? [];

        if (list.Count == 0)
            return true;

        return list.Any(p => Regex.IsMatch(host, "^" + Regex.Escape(p.Trim()).Replace("\\*", "[^/]*") + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)));
    }

    /// <summary>
    /// Whether a certificate's SHA-256 fingerprint is <paramref name="expected"/> (hex, colons and case ignored).
    /// </summary>
    public static bool CertificateMatches(string expected, byte[] rawCertificate)
    {
        if (string.IsNullOrWhiteSpace(expected) || rawCertificate == null)
            return false;

        var hex = expected.Replace(":", "").Replace(" ", "").Replace("-", "").Trim();

        if (hex.StartsWith("SHA256", StringComparison.OrdinalIgnoreCase))
            hex = hex[6..].TrimStart('=');

        return string.Equals(hex, Convert.ToHexString(SHA256.HashData(rawCertificate)), StringComparison.OrdinalIgnoreCase);
    }
}
