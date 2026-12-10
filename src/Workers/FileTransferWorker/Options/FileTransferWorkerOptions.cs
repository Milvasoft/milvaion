using FileTransferWorker.Jobs;

namespace FileTransferWorker.Options;

/// <summary>
/// Configuration options for the File Transfer Worker.
/// </summary>
/// <remarks>
/// Files move between jobs through a workspace: a folder under <see cref="WorkingDirectory"/> named after the job data's
/// <c>WorkspaceId</c> (in a workflow, <c>{{ run.id }}</c>). Remote endpoints are either named connections defined here
/// or, when <see cref="AllowInlineConnections"/> is on, given in job data with <c>{{secret:name}}</c> references.
/// </remarks>
public class FileTransferWorkerOptions
{
    /// <summary>
    /// Configuration section key in appsettings.json.
    /// </summary>
    public const string SectionKey = "FileTransferWorker";

    /// <summary>
    /// Folder that holds the workspaces. Every job works in a subfolder of it. When several instances of the worker run the
    /// steps of one workflow, this must be a volume they share. Default: <c>./workspaces</c>.
    /// </summary>
    public string WorkingDirectory { get; set; } = "./workspaces";

    /// <summary>
    /// Workspaces not used for this many hours are deleted. 0 = never. Default: 24.
    /// </summary>
    public int WorkspaceRetentionHours { get; set; } = 24;

    /// <summary>
    /// Named remote endpoints jobs may use. The names are offered in the dashboard's job data form.
    /// </summary>
    public Dictionary<string, EndpointConnectionConfig> Connections { get; set; } = [];

    /// <summary>
    /// Named PGP keys jobs may use. The names are offered in the dashboard's job data form.
    /// </summary>
    public Dictionary<string, PgpKeyConfig> PgpKeys { get; set; } = [];

    /// <summary>
    /// Whether job data may give its own host and credentials instead of a named connection. Default: true.
    /// </summary>
    public bool AllowInlineConnections { get; set; } = true;

    /// <summary>
    /// Hosts that inline endpoints may reach, as names or <c>*</c> wildcards. Empty: any host. Named connections are not checked.
    /// </summary>
    public List<string> AllowedHosts { get; set; } = [];

    /// <summary>
    /// Whether an SFTP endpoint without <c>HostKeyFingerprint</c> accepts any server key. Default: false. A fingerprint that is
    /// given is always checked.
    /// </summary>
    public bool AllowUnknownHostKeys { get; set; }

    /// <summary>
    /// Whether FTPS accepts server certificates that do not validate (self-signed, wrong name, expired) when the endpoint
    /// pins none with <c>CertificateFingerprint</c>. Default: false.
    /// </summary>
    public bool AllowInvalidCertificates { get; set; }

    /// <summary>
    /// Seconds to wait for a connection and its login. Default: 30.
    /// </summary>
    public int ConnectTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Most files one job transfers, moves, deletes, packs or processes. Default: 1000.
    /// </summary>
    public int MaxFilesPerJob { get; set; } = 1000;

    /// <summary>
    /// Most entries a listing reads before it stops, recursion included. Default: 10000.
    /// </summary>
    public int MaxListEntries { get; set; } = 10000;

    /// <summary>
    /// Largest file a job transfers. 0 = no limit. Default: 0.
    /// </summary>
    public long MaxFileSizeBytes { get; set; }

    /// <summary>
    /// Most bytes one decompression may write, so that an archive bomb cannot fill the disk. Default: 10 GiB.
    /// </summary>
    public long MaxExtractedBytes { get; set; } = 10L * 1024 * 1024 * 1024;

    /// <summary>
    /// Most entries one decompression may write. Default: 100000.
    /// </summary>
    public int MaxArchiveEntries { get; set; } = 100_000;

    /// <summary>
    /// Checks the options and returns what is wrong with them; an empty list means they are valid.
    /// </summary>
    public List<string> Validate()
    {
        var errors = new List<string>();

        if (string.IsNullOrWhiteSpace(WorkingDirectory))
            errors.Add("FileTransferWorker:WorkingDirectory is required.");

        if (WorkspaceRetentionHours < 0)
            errors.Add("FileTransferWorker:WorkspaceRetentionHours cannot be negative.");

        if (ConnectTimeoutSeconds <= 0)
            errors.Add("FileTransferWorker:ConnectTimeoutSeconds must be greater than 0.");

        if (MaxFilesPerJob <= 0)
            errors.Add("FileTransferWorker:MaxFilesPerJob must be greater than 0.");

        if (MaxListEntries <= 0)
            errors.Add("FileTransferWorker:MaxListEntries must be greater than 0.");

        if (MaxFileSizeBytes < 0)
            errors.Add("FileTransferWorker:MaxFileSizeBytes cannot be negative.");

        if (MaxExtractedBytes <= 0)
            errors.Add("FileTransferWorker:MaxExtractedBytes must be greater than 0.");

        if (MaxArchiveEntries <= 0)
            errors.Add("FileTransferWorker:MaxArchiveEntries must be greater than 0.");

        foreach (var (name, connection) in Connections ?? [])
        {
            var prefix = $"FileTransferWorker:Connections:{name}";

            if (connection == null)
            {
                errors.Add($"{prefix} is empty.");
                continue;
            }

            if (connection.Protocol == FileProtocol.Local)
            {
                errors.Add($"{prefix}:Protocol cannot be Local. The workspace is used when a job gives no endpoint.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(connection.Host))
                errors.Add($"{prefix}:Host is required.");

            if (connection.Port is < 0 or > 65535)
                errors.Add($"{prefix}:Port must be between 1 and 65535 (0 = the protocol's default).");

            if (connection.Protocol == FileProtocol.Smb)
            {
                if (string.IsNullOrWhiteSpace(connection.Share))
                    errors.Add($"{prefix}:Share is required for SMB.");

                if (connection.Port is not 0 and not 445)
                    errors.Add($"{prefix}:Port must be 445 for SMB.");
            }

            if (connection.Protocol == FileProtocol.Sftp)
            {
                if (string.IsNullOrWhiteSpace(connection.Username))
                    errors.Add($"{prefix}:Username is required for SFTP.");

                if (string.IsNullOrEmpty(connection.Password) && string.IsNullOrEmpty(connection.PrivateKey) && string.IsNullOrEmpty(connection.PrivateKeyFile))
                    errors.Add($"{prefix} needs a Password, a PrivateKey or a PrivateKeyFile.");

                if (string.IsNullOrWhiteSpace(connection.HostKeyFingerprint) && !AllowUnknownHostKeys)
                    errors.Add($"{prefix}:HostKeyFingerprint is required while AllowUnknownHostKeys is false.");
            }
        }

        foreach (var (name, key) in PgpKeys ?? [])
        {
            if (key == null || (string.IsNullOrWhiteSpace(key.PublicKey) && string.IsNullOrWhiteSpace(key.PrivateKey)
                                && string.IsNullOrWhiteSpace(key.PublicKeyFile) && string.IsNullOrWhiteSpace(key.PrivateKeyFile)))
                errors.Add($"FileTransferWorker:PgpKeys:{name} needs a public key, a private key, or both.");
        }

        return errors;
    }
}

/// <summary>
/// A named remote endpoint.
/// </summary>
public class EndpointConnectionConfig
{
    /// <summary>
    /// Shown in the dashboard.
    /// </summary>
    public string Description { get; set; }

    /// <summary>
    /// Protocol of the endpoint.
    /// </summary>
    public FileProtocol Protocol { get; set; } = FileProtocol.Sftp;

    /// <summary>
    /// Host name or IP address.
    /// </summary>
    public string Host { get; set; }

    /// <summary>
    /// Port. 0 = the protocol's default (SFTP 22, FTP and explicit FTPS 21, implicit FTPS 990, SMB 445).
    /// </summary>
    public int Port { get; set; }

    /// <summary>
    /// User name. Empty for anonymous FTP or guest SMB.
    /// </summary>
    public string Username { get; set; }

    /// <summary>
    /// Password. Supply it from an environment variable or a mounted secret, never in a committed file.
    /// </summary>
    public string Password { get; set; }

    /// <summary>
    /// SFTP private key in OpenSSH or PEM format.
    /// </summary>
    public string PrivateKey { get; set; }

    /// <summary>
    /// Path of an SFTP private key file on the worker.
    /// </summary>
    public string PrivateKeyFile { get; set; }

    /// <summary>
    /// Passphrase of the private key.
    /// </summary>
    public string PrivateKeyPassphrase { get; set; }

    /// <summary>
    /// SFTP: expected host key fingerprint, <c>SHA256:...</c> or MD5 <c>aa:bb:...</c>.
    /// </summary>
    public string HostKeyFingerprint { get; set; }

    /// <summary>
    /// FTPS: SHA-256 fingerprint (hex) of the server certificate to accept, whatever its chain says.
    /// </summary>
    public string CertificateFingerprint { get; set; }

    /// <summary>
    /// SMB: share name.
    /// </summary>
    public string Share { get; set; }

    /// <summary>
    /// SMB: domain of the user.
    /// </summary>
    public string Domain { get; set; }

    /// <summary>
    /// Folder that job paths are relative to; jobs cannot leave it. Empty: the login folder (SFTP, FTP) or the share root (SMB).
    /// </summary>
    public string BasePath { get; set; }
}

/// <summary>
/// A named PGP key pair, or one half of it.
/// </summary>
public class PgpKeyConfig
{
    /// <summary>
    /// Shown in the dashboard.
    /// </summary>
    public string Description { get; set; }

    /// <summary>
    /// ASCII-armored public key, used to encrypt and to verify.
    /// </summary>
    public string PublicKey { get; set; }

    /// <summary>
    /// Path of an ASCII-armored or binary public key file on the worker.
    /// </summary>
    public string PublicKeyFile { get; set; }

    /// <summary>
    /// ASCII-armored private key, used to decrypt and to sign.
    /// </summary>
    public string PrivateKey { get; set; }

    /// <summary>
    /// Path of a private key file on the worker.
    /// </summary>
    public string PrivateKeyFile { get; set; }

    /// <summary>
    /// Passphrase of the private key.
    /// </summary>
    public string Passphrase { get; set; }
}
