using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace FileTransferWorker.Jobs;

#region Enums

/// <summary>
/// Protocol of an endpoint.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FileProtocol
{
    /// <summary>
    /// The job's workspace on the worker.
    /// </summary>
    Local,

    /// <summary>
    /// SFTP (SSH file transfer).
    /// </summary>
    Sftp,

    /// <summary>
    /// Plain FTP. Credentials and data travel unencrypted.
    /// </summary>
    Ftp,

    /// <summary>
    /// FTP with explicit TLS (AUTH TLS on port 21).
    /// </summary>
    Ftps,

    /// <summary>
    /// FTP with implicit TLS (port 990).
    /// </summary>
    FtpsImplicit,

    /// <summary>
    /// SMB 2/3 file share.
    /// </summary>
    Smb
}

/// <summary>
/// What to do when the target file already exists.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OverwritePolicy
{
    /// <summary>
    /// Replace the existing file.
    /// </summary>
    Overwrite,

    /// <summary>
    /// Keep the existing file and skip this one.
    /// </summary>
    Skip,

    /// <summary>
    /// Fail the job before anything is transferred.
    /// </summary>
    Fail,

    /// <summary>
    /// Replace the existing file only when the source was modified later. Unknown times count as newer.
    /// </summary>
    IfNewer,

    /// <summary>
    /// Replace the existing file only when the sizes differ.
    /// </summary>
    IfSizeDiffers
}

/// <summary>
/// Archive format.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ArchiveFormat
{
    /// <summary>
    /// Decompression only: decide from the file name and its first bytes.
    /// </summary>
    Auto,

    /// <summary>
    /// ZIP archive.
    /// </summary>
    Zip,

    /// <summary>
    /// Tar archive compressed with gzip (.tar.gz, .tgz).
    /// </summary>
    TarGz,

    /// <summary>
    /// Uncompressed tar archive.
    /// </summary>
    Tar,

    /// <summary>
    /// Gzip of single files: each file becomes file.gz.
    /// </summary>
    Gzip
}

/// <summary>
/// Compression level.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ArchiveCompressionLevel
{
    /// <summary>
    /// Balance of speed and size.
    /// </summary>
    Optimal,

    /// <summary>
    /// Fastest, larger output.
    /// </summary>
    Fastest,

    /// <summary>
    /// Smallest output, slowest.
    /// </summary>
    SmallestSize,

    /// <summary>
    /// Store without compression.
    /// </summary>
    NoCompression
}

/// <summary>
/// Kind of PGP signature.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PgpSignatureMode
{
    /// <summary>
    /// The signed file contains the content and the signature.
    /// </summary>
    Attached,

    /// <summary>
    /// The signature is a separate file (.sig, or .asc when armored).
    /// </summary>
    Detached,

    /// <summary>
    /// Clear-signed text: readable content with an armored signature.
    /// </summary>
    Clear
}

#endregion

#region Endpoint

/// <summary>
/// Where files are: a named connection, a host given here, or (when empty) the job's workspace.
/// </summary>
public class EndpointSettings
{
    /// <summary>
    /// Configuration key for dynamic enum values (connection names).
    /// </summary>
    public const string ConnectionsConfigKey = "FileTransferWorker:Connections";

    /// <summary>
    /// Name of a connection configured in the worker's FileTransferWorker:Connections section.
    /// </summary>
    [Description("Connection configured on the worker. Leave empty to give protocol, host and credentials below.")]
    [DynamicEnum(ConnectionsConfigKey)]
    public string Connection { get; set; }

    /// <summary>
    /// Protocol, when no connection is selected. Local is the job's workspace.
    /// </summary>
    [DefaultValue(FileProtocol.Sftp)]
    [Description("Protocol when no connection is selected: Sftp, Ftp, Ftps (explicit TLS), FtpsImplicit, Smb, or Local (the workspace)")]
    public FileProtocol Protocol { get; set; } = FileProtocol.Sftp;

    /// <summary>
    /// Host name or IP address.
    /// </summary>
    [Description("Host name or IP address (when no connection is selected)")]
    public string Host { get; set; }

    /// <summary>
    /// Port; 0 = the protocol's default.
    /// </summary>
    [DefaultValue(0)]
    [Description("Port (0 = default: SFTP 22, FTP/FTPS 21, implicit FTPS 990, SMB 445)")]
    public int Port { get; set; }

    /// <summary>
    /// User name.
    /// </summary>
    [Description("User name (empty for anonymous FTP)")]
    public string Username { get; set; }

    /// <summary>
    /// Password. Use a secret reference.
    /// </summary>
    [Description("Password. Use a secret reference, e.g. {{secret:sftp-password}}")]
    public string Password { get; set; }

    /// <summary>
    /// SFTP private key. Use a secret reference.
    /// </summary>
    [Description("SFTP private key (OpenSSH or PEM text). Use a secret reference.")]
    public string PrivateKey { get; set; }

    /// <summary>
    /// Passphrase of the private key. Use a secret reference.
    /// </summary>
    [Description("Passphrase of the private key. Use a secret reference.")]
    public string PrivateKeyPassphrase { get; set; }

    /// <summary>
    /// SFTP host key fingerprint.
    /// </summary>
    [Description("SFTP host key fingerprint, e.g. SHA256:AbC... (ssh-keyscan host | ssh-keygen -lf -)")]
    public string HostKeyFingerprint { get; set; }

    /// <summary>
    /// FTPS certificate SHA-256 fingerprint to pin.
    /// </summary>
    [Description("FTPS: SHA-256 fingerprint (hex) of the server certificate to accept, e.g. for a self-signed certificate")]
    public string CertificateFingerprint { get; set; }

    /// <summary>
    /// SMB share name.
    /// </summary>
    [Description("SMB share name")]
    public string Share { get; set; }

    /// <summary>
    /// SMB domain.
    /// </summary>
    [Description("SMB domain of the user (optional)")]
    public string Domain { get; set; }

    /// <summary>
    /// Folder that paths are relative to. With a connection, it is a subfolder of the connection's base path.
    /// </summary>
    [Description("Folder the job's paths are relative to; the job cannot leave it (optional)")]
    public string BasePath { get; set; }
}

#endregion

#region Job data

/// <summary>
/// Common job data: the workspace that local files are read from and written to.
/// </summary>
public abstract class WorkspaceJobData
{
    /// <summary>
    /// Workspace name. Jobs that give the same name share files. In a workflow use <c>{{ run.id }}</c>.
    /// </summary>
    [Description("Workspace shared by the steps that give the same value; in a workflow use {{ run.id }}. Empty: a workspace of this execution only.")]
    public string WorkspaceId { get; set; }
}

/// <summary>
/// Lists files of an endpoint.
/// </summary>
public class FileListJobData : WorkspaceJobData
{
    /// <summary>
    /// Endpoint to list. Empty: the workspace.
    /// </summary>
    [Description("Endpoint to list (empty: the workspace)")]
    public EndpointSettings Endpoint { get; set; }

    /// <summary>
    /// Folder to list.
    /// </summary>
    [DefaultValue("/")]
    [Description("Folder to list, relative to the base path")]
    public string Path { get; set; } = "/";

    /// <summary>
    /// Glob the files must match.
    /// </summary>
    [Description("Glob filter: *.csv, report-??.txt, **/*.{csv,txt}. Without '/' it matches the file name; with '/' the path below Path.")]
    public string Pattern { get; set; }

    /// <summary>
    /// List subfolders too.
    /// </summary>
    [DefaultValue(false)]
    [Description("Include files of subfolders")]
    public bool Recursive { get; set; }

    /// <summary>
    /// Include folders in the result.
    /// </summary>
    [DefaultValue(false)]
    [Description("Include folders in the result")]
    public bool IncludeDirectories { get; set; }

    /// <summary>
    /// Fail when nothing matches.
    /// </summary>
    [DefaultValue(false)]
    [Description("Fail when no file matches")]
    public bool FailIfEmpty { get; set; }
}

/// <summary>
/// Common data of jobs that copy files from one place to another.
/// </summary>
public abstract class TransferJobDataBase : WorkspaceJobData
{
    /// <summary>
    /// Glob the files must match.
    /// </summary>
    [Description("Glob filter when the source path is a folder: *.csv, **/*.{csv,txt}. Empty: every file.")]
    public string Pattern { get; set; }

    /// <summary>
    /// Include subfolders.
    /// </summary>
    [DefaultValue(false)]
    [Description("Include files of subfolders (their folder structure is kept unless Flatten is on)")]
    public bool Recursive { get; set; }

    /// <summary>
    /// Put every file directly into the target folder.
    /// </summary>
    [DefaultValue(false)]
    [Description("Put every file directly into the target folder instead of keeping subfolders")]
    public bool Flatten { get; set; }

    /// <summary>
    /// What to do when a target file exists.
    /// </summary>
    [DefaultValue(OverwritePolicy.Overwrite)]
    [Description("When a target file exists: Overwrite, Skip, Fail, IfNewer or IfSizeDiffers")]
    public OverwritePolicy Overwrite { get; set; } = OverwritePolicy.Overwrite;

    /// <summary>
    /// Delete each source file after it was transferred.
    /// </summary>
    [DefaultValue(false)]
    [Description("Delete each source file after it was transferred (skipped files are kept)")]
    public bool DeleteSourceAfter { get; set; }

    /// <summary>
    /// Fail when nothing matches.
    /// </summary>
    [DefaultValue(false)]
    [Description("Fail when no file matches")]
    public bool FailIfEmpty { get; set; }
}

/// <summary>
/// Downloads files from an endpoint into the workspace.
/// </summary>
public class FileDownloadJobData : TransferJobDataBase
{
    /// <summary>
    /// Endpoint to download from.
    /// </summary>
    [Required]
    [Description("Endpoint to download from")]
    public EndpointSettings Endpoint { get; set; }

    /// <summary>
    /// Remote file or folder.
    /// </summary>
    [Required]
    [Description("Remote file, or folder whose files (filtered by Pattern) are downloaded")]
    public string RemotePath { get; set; }

    /// <summary>
    /// Workspace folder to write into.
    /// </summary>
    [Description("Workspace folder to write into (empty: the workspace root)")]
    public string LocalPath { get; set; }
}

/// <summary>
/// Uploads files from the workspace to an endpoint.
/// </summary>
public class FileUploadJobData : TransferJobDataBase
{
    /// <summary>
    /// Endpoint to upload to.
    /// </summary>
    [Required]
    [Description("Endpoint to upload to")]
    public EndpointSettings Endpoint { get; set; }

    /// <summary>
    /// Workspace file or folder.
    /// </summary>
    [Description("Workspace file, or folder whose files (filtered by Pattern) are uploaded (empty: the workspace root)")]
    public string LocalPath { get; set; }

    /// <summary>
    /// Remote folder to upload into.
    /// </summary>
    [Required]
    [Description("Remote folder to upload into; missing folders are created")]
    public string RemotePath { get; set; }
}

/// <summary>
/// Copies files from one endpoint to another.
/// </summary>
public class FileCopyJobData : TransferJobDataBase
{
    /// <summary>
    /// Endpoint to read from.
    /// </summary>
    [Required]
    [Description("Endpoint to copy from (protocol Local: the workspace)")]
    public EndpointSettings Source { get; set; }

    /// <summary>
    /// Source file or folder.
    /// </summary>
    [Required]
    [Description("Source file, or folder whose files (filtered by Pattern) are copied")]
    public string SourcePath { get; set; }

    /// <summary>
    /// Endpoint to write to.
    /// </summary>
    [Required]
    [Description("Endpoint to copy to (protocol Local: the workspace)")]
    public EndpointSettings Target { get; set; }

    /// <summary>
    /// Target folder.
    /// </summary>
    [Description("Target folder; missing folders are created (empty: the base path)")]
    public string TargetPath { get; set; }
}

/// <summary>
/// Moves or renames files on one endpoint.
/// </summary>
public class FileMoveJobData : WorkspaceJobData
{
    /// <summary>
    /// Endpoint. Empty: the workspace.
    /// </summary>
    [Description("Endpoint (empty: the workspace)")]
    public EndpointSettings Endpoint { get; set; }

    /// <summary>
    /// File or folder to move; with a pattern, the folder whose matching files are moved.
    /// </summary>
    [Required]
    [Description("File or folder to move. With a Pattern: the folder whose matching files are moved.")]
    public string From { get; set; }

    /// <summary>
    /// New path, or a folder (ending with '/', or existing) to move into.
    /// </summary>
    [Required]
    [Description("New path, or a folder to move into (end it with '/' or name an existing folder)")]
    public string To { get; set; }

    /// <summary>
    /// Glob of the files to move from the From folder.
    /// </summary>
    [Description("Glob of the files to move out of the From folder (optional)")]
    public string Pattern { get; set; }

    /// <summary>
    /// Include subfolders when a pattern is given.
    /// </summary>
    [DefaultValue(false)]
    [Description("With a Pattern: include files of subfolders")]
    public bool Recursive { get; set; }

    /// <summary>
    /// What to do when the target exists.
    /// </summary>
    [DefaultValue(OverwritePolicy.Fail)]
    [Description("When the target exists: Overwrite, Skip, Fail, IfNewer or IfSizeDiffers")]
    public OverwritePolicy Overwrite { get; set; } = OverwritePolicy.Fail;
}

/// <summary>
/// Deletes files on an endpoint.
/// </summary>
public class FileDeleteJobData : WorkspaceJobData
{
    /// <summary>
    /// Endpoint. Empty: the workspace.
    /// </summary>
    [Description("Endpoint (empty: the workspace)")]
    public EndpointSettings Endpoint { get; set; }

    /// <summary>
    /// File to delete, or folder whose matching files are deleted.
    /// </summary>
    [Required]
    [Description("File to delete, or folder whose files matching Pattern are deleted")]
    public string Path { get; set; }

    /// <summary>
    /// Glob of the files to delete from the folder.
    /// </summary>
    [Description("Glob of the files to delete from the folder")]
    public string Pattern { get; set; }

    /// <summary>
    /// Include subfolders when a pattern is given.
    /// </summary>
    [DefaultValue(false)]
    [Description("With a Pattern: include files of subfolders")]
    public bool Recursive { get; set; }

    /// <summary>
    /// Delete the folder named by Path with everything in it.
    /// </summary>
    [DefaultValue(false)]
    [Description("When Path is a folder and no Pattern is given: delete the folder with everything in it")]
    public bool DeleteDirectory { get; set; }

    /// <summary>
    /// Fail when the path does not exist.
    /// </summary>
    [DefaultValue(true)]
    [Description("Fail when the path does not exist")]
    public bool ErrorOnMissing { get; set; } = true;
}

/// <summary>
/// Packs workspace files into an archive, or gzips them one by one.
/// </summary>
public class ArchiveCompressJobData : WorkspaceJobData
{
    /// <summary>
    /// Archive format.
    /// </summary>
    [DefaultValue(ArchiveFormat.Zip)]
    [Description("Zip, TarGz, Tar, or Gzip (each file becomes file.gz)")]
    public ArchiveFormat Format { get; set; } = ArchiveFormat.Zip;

    /// <summary>
    /// Workspace file or folder to pack.
    /// </summary>
    [Description("Workspace file or folder to pack (empty: the workspace root)")]
    public string SourcePath { get; set; }

    /// <summary>
    /// Glob of the files to pack.
    /// </summary>
    [Description("Glob of the files to pack (empty: every file)")]
    public string Pattern { get; set; }

    /// <summary>
    /// Include subfolders.
    /// </summary>
    [DefaultValue(true)]
    [Description("Include files of subfolders")]
    public bool Recursive { get; set; } = true;

    /// <summary>
    /// Archive to write. For Gzip, the folder to write the .gz files into (empty: next to each file).
    /// </summary>
    [Description("Workspace path of the archive, e.g. out/export.zip. For Gzip: folder for the .gz files (empty: next to each file).")]
    public string OutputPath { get; set; }

    /// <summary>
    /// Compression level.
    /// </summary>
    [DefaultValue(ArchiveCompressionLevel.Optimal)]
    [Description("Optimal, Fastest, SmallestSize or NoCompression")]
    public ArchiveCompressionLevel CompressionLevel { get; set; } = ArchiveCompressionLevel.Optimal;

    /// <summary>
    /// Replace an existing archive.
    /// </summary>
    [DefaultValue(true)]
    [Description("Replace an existing archive")]
    public bool Overwrite { get; set; } = true;

    /// <summary>
    /// Delete the packed files afterwards.
    /// </summary>
    [DefaultValue(false)]
    [Description("Delete the packed files afterwards")]
    public bool DeleteSources { get; set; }
}

/// <summary>
/// Unpacks an archive in the workspace.
/// </summary>
public class ArchiveDecompressJobData : WorkspaceJobData
{
    /// <summary>
    /// Workspace path of the archive.
    /// </summary>
    [Required]
    [Description("Workspace path of the archive")]
    public string Path { get; set; }

    /// <summary>
    /// Archive format; Auto decides from the name and content.
    /// </summary>
    [DefaultValue(ArchiveFormat.Auto)]
    [Description("Auto, Zip, TarGz, Tar or Gzip")]
    public ArchiveFormat Format { get; set; } = ArchiveFormat.Auto;

    /// <summary>
    /// Workspace folder to unpack into.
    /// </summary>
    [Description("Workspace folder to unpack into (empty: the archive's folder)")]
    public string OutputPath { get; set; }

    /// <summary>
    /// What to do when an unpacked file exists.
    /// </summary>
    [DefaultValue(OverwritePolicy.Overwrite)]
    [Description("When an unpacked file exists: Overwrite, Skip or Fail")]
    public OverwritePolicy Overwrite { get; set; } = OverwritePolicy.Overwrite;

    /// <summary>
    /// Delete the archive afterwards.
    /// </summary>
    [DefaultValue(false)]
    [Description("Delete the archive afterwards")]
    public bool DeleteArchive { get; set; }
}

/// <summary>
/// Common data of the PGP jobs: which workspace files and which keys.
/// </summary>
public abstract class PgpJobDataBase : WorkspaceJobData
{
    /// <summary>
    /// Configuration key for dynamic enum values (PGP key names).
    /// </summary>
    public const string KeysConfigKey = "FileTransferWorker:PgpKeys";

    /// <summary>
    /// Workspace file, or folder whose matching files are processed.
    /// </summary>
    [Required]
    [Description("Workspace file, or folder whose files matching Pattern are processed")]
    public string Path { get; set; }

    /// <summary>
    /// Glob of the files to process from the folder.
    /// </summary>
    [Description("Glob of the files to process when Path is a folder")]
    public string Pattern { get; set; }

    /// <summary>
    /// Key configured on the worker.
    /// </summary>
    [Description("PGP key configured on the worker. Leave empty to give keys below.")]
    [DynamicEnum(KeysConfigKey)]
    public string Key { get; set; }

    /// <summary>
    /// Folder to write the output files into.
    /// </summary>
    [Description("Workspace folder for the output files (empty: next to each input)")]
    public string OutputPath { get; set; }

    /// <summary>
    /// Delete each input file afterwards.
    /// </summary>
    [DefaultValue(false)]
    [Description("Delete each input file after it was processed")]
    public bool DeleteSource { get; set; }
}

/// <summary>
/// Encrypts workspace files.
/// </summary>
public class PgpEncryptJobData : PgpJobDataBase
{
    /// <summary>
    /// Recipients' public keys (armored). Use secret references.
    /// </summary>
    [Description("Recipients' ASCII-armored public keys, when no Key is selected")]
    public List<string> PublicKeys { get; set; }

    /// <summary>
    /// Also sign with this private key.
    /// </summary>
    [DefaultValue(false)]
    [Description("Also sign with the private key (of the selected Key, or PrivateKey below)")]
    public bool Sign { get; set; }

    /// <summary>
    /// Private key for signing. Use a secret reference.
    /// </summary>
    [Description("Private key for signing (armored). Use a secret reference.")]
    public string PrivateKey { get; set; }

    /// <summary>
    /// Passphrase of the private key. Use a secret reference.
    /// </summary>
    [Description("Passphrase of the private key. Use a secret reference.")]
    public string Passphrase { get; set; }

    /// <summary>
    /// ASCII-armor the output.
    /// </summary>
    [DefaultValue(false)]
    [Description("Write ASCII-armored text instead of binary")]
    public bool Armor { get; set; }

    /// <summary>
    /// Extension added to the output files.
    /// </summary>
    [DefaultValue(".pgp")]
    [Description("Extension added to each output file")]
    public string OutputExtension { get; set; } = ".pgp";
}

/// <summary>
/// Decrypts workspace files.
/// </summary>
public class PgpDecryptJobData : PgpJobDataBase
{
    /// <summary>
    /// Private key (armored). Use a secret reference.
    /// </summary>
    [Description("Private key (armored), when no Key is selected. Use a secret reference.")]
    public string PrivateKey { get; set; }

    /// <summary>
    /// Passphrase of the private key. Use a secret reference.
    /// </summary>
    [Description("Passphrase of the private key. Use a secret reference.")]
    public string Passphrase { get; set; }

    /// <summary>
    /// Require a valid signature of the sender.
    /// </summary>
    [DefaultValue(false)]
    [Description("Require a valid signature by the sender's public key")]
    public bool VerifySignature { get; set; }

    /// <summary>
    /// Sender's public key, for <see cref="VerifySignature"/>.
    /// </summary>
    [Description("Sender's public key (armored) for VerifySignature")]
    public string SenderPublicKey { get; set; }
}

/// <summary>
/// Signs workspace files.
/// </summary>
public class PgpSignJobData : PgpJobDataBase
{
    /// <summary>
    /// Private key (armored). Use a secret reference.
    /// </summary>
    [Description("Private key (armored), when no Key is selected. Use a secret reference.")]
    public string PrivateKey { get; set; }

    /// <summary>
    /// Passphrase of the private key. Use a secret reference.
    /// </summary>
    [Description("Passphrase of the private key. Use a secret reference.")]
    public string Passphrase { get; set; }

    /// <summary>
    /// Kind of signature.
    /// </summary>
    [DefaultValue(PgpSignatureMode.Detached)]
    [Description("Attached (file.pgp), Detached (file.sig, or file.asc when armored) or Clear (file.asc)")]
    public PgpSignatureMode Mode { get; set; } = PgpSignatureMode.Detached;

    /// <summary>
    /// ASCII-armor the output.
    /// </summary>
    [DefaultValue(false)]
    [Description("Write ASCII-armored text instead of binary (Clear is always armored)")]
    public bool Armor { get; set; }
}

/// <summary>
/// Verifies signatures of workspace files.
/// </summary>
public class PgpVerifyJobData : PgpJobDataBase
{
    /// <summary>
    /// Signer's public key (armored).
    /// </summary>
    [Description("Signer's public key (armored), when no Key is selected")]
    public string PublicKey { get; set; }

    /// <summary>
    /// Kind of signature.
    /// </summary>
    [DefaultValue(PgpSignatureMode.Detached)]
    [Description("Attached, Detached or Clear")]
    public PgpSignatureMode Mode { get; set; } = PgpSignatureMode.Detached;

    /// <summary>
    /// Extension of detached signature files.
    /// </summary>
    [DefaultValue(".sig")]
    [Description("Detached: extension of the signature next to each file (.sig, .asc)")]
    public string SignatureExtension { get; set; } = ".sig";

    /// <summary>
    /// Write the signed content of attached signatures.
    /// </summary>
    [DefaultValue(false)]
    [Description("Attached: also write the signed content (the name without .pgp/.gpg/.asc)")]
    public bool ExtractContent { get; set; }

    /// <summary>
    /// Fail when a signature is not valid.
    /// </summary>
    [DefaultValue(true)]
    [Description("Fail the job when a signature is not valid (otherwise only the result says so)")]
    public bool FailOnInvalid { get; set; } = true;
}

#endregion

#region Results

/// <summary>
/// Result of every job of this worker: the files it produced or found, in a shape later workflow steps can read.
/// </summary>
public class FileJobResult
{
    /// <summary>
    /// Workspace the job used; pass it to the next step as WorkspaceId.
    /// </summary>
    public string WorkspaceId { get; set; }

    /// <summary>
    /// Endpoint the files are on, e.g. <c>sftp://user@host:22/base</c>, or <c>workspace</c>.
    /// </summary>
    public string Location { get; set; }

    /// <summary>
    /// Files produced, transferred, found or processed.
    /// </summary>
    public List<FileEntry> Files { get; set; } = [];

    /// <summary>
    /// Number of <see cref="Files"/>.
    /// </summary>
    public int Count { get; set; }

    /// <summary>
    /// Sum of the sizes of <see cref="Files"/>.
    /// </summary>
    public long TotalBytes { get; set; }

    /// <summary>
    /// Files that were not processed, with the reason.
    /// </summary>
    public List<SkippedFile> Skipped { get; set; } = [];

    /// <summary>
    /// Source files deleted after a transfer or a move.
    /// </summary>
    public List<string> Deleted { get; set; } = [];

    /// <summary>
    /// Whether a limit cut the listing short.
    /// </summary>
    public bool Truncated { get; set; }
}

/// <summary>
/// A file in a result.
/// </summary>
public class FileEntry
{
    /// <summary>
    /// File name.
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// Path relative to the base path (remote: <c>/in/a.csv</c>) or the workspace (<c>in/a.csv</c>). Pass it to the next step.
    /// </summary>
    public string Path { get; set; }

    /// <summary>
    /// Size in bytes.
    /// </summary>
    public long Size { get; set; }

    /// <summary>
    /// Last modification time (UTC), when known.
    /// </summary>
    public DateTimeOffset? Modified { get; set; }

    /// <summary>
    /// Whether this is a folder.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsDirectory { get; set; }

    /// <summary>
    /// The file it came from, for transfers, moves and conversions.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string SourcePath { get; set; }

    /// <summary>
    /// PGP verify: whether the signature is valid.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Verified { get; set; }
}

/// <summary>
/// A file that was not processed.
/// </summary>
public class SkippedFile
{
    /// <summary>
    /// Path of the file.
    /// </summary>
    public string Path { get; set; }

    /// <summary>
    /// Why it was skipped.
    /// </summary>
    public string Reason { get; set; }
}

#endregion
