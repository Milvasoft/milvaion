namespace Milvaion.Application.Utils.Models.Options;

/// <summary>
/// Where files that jobs, workflow steps and users upload are kept. Bound from <c>FileStore</c>.
/// </summary>
public class FileStoreOptions
{
    /// <summary>
    /// Section key in configuration files.
    /// </summary>
    public const string SectionKey = "FileStore";

    /// <summary>
    /// <c>Local</c> (default: a directory of the API), <c>S3</c> (AWS S3 and S3-compatible services such as SeaweedFS,
    /// MinIO and Cloudflare R2), <c>AzureBlob</c>, or <c>None</c> to turn files off.
    /// </summary>
    public string Provider { get; set; } = FileStoreProviders.Local;

    /// <summary>
    /// Prefix put before every object key, for a bucket or container shared with other data. Example: <c>milvaion/</c>.
    /// </summary>
    public string KeyPrefix { get; set; }

    /// <summary>
    /// Whether clients up- and download directly from the storage service with presigned URLs. When false, or when the
    /// provider cannot presign (Local), the API hands out its own short-lived signed URLs and passes the bytes through.
    /// Turn it off when the storage service is not reachable at the same address from workers and browsers, as in the
    /// docker compose files. Default: true.
    /// </summary>
    public bool DirectAccess { get; set; } = true;

    /// <summary>
    /// Key that signs the API's own up- and download URLs (at least 32 characters). Every API instance must have the
    /// same one. When empty, each instance makes a random key at start, which only works with one instance.
    /// </summary>
    public string SigningKey { get; set; }

    /// <summary>
    /// How long an upload or download URL works, in minutes. Default: 15.
    /// </summary>
    public int UrlExpiryMinutes { get; set; } = 15;

    /// <summary>
    /// Largest file accepted, in megabytes. Default: 1024 (1 GiB).
    /// </summary>
    public long MaxFileSizeMb { get; set; } = 1024;

    /// <summary>
    /// Days a file is kept when the uploader does not say. 0 keeps files until they are deleted. Default: 30.
    /// </summary>
    public int DefaultRetentionDays { get; set; } = 30;

    /// <summary>
    /// Most days an uploader may ask to keep a file. 0 means no limit. Default: 365.
    /// </summary>
    public int MaxRetentionDays { get; set; } = 365;

    /// <summary>
    /// Hours after which an upload that was started but never confirmed is removed. Default: 24.
    /// </summary>
    public int PendingUploadHours { get; set; } = 24;

    /// <summary>
    /// How often the retention service looks for expired files, in minutes. 0 disables it. Default: 60.
    /// </summary>
    public int CleanupIntervalMinutes { get; set; } = 60;

    /// <summary>
    /// Local disk settings.
    /// </summary>
    public LocalFileStoreOptions Local { get; set; } = new();

    /// <summary>
    /// S3-compatible storage settings.
    /// </summary>
    public S3FileStoreOptions S3 { get; set; } = new();

    /// <summary>
    /// Azure Blob Storage settings.
    /// </summary>
    public AzureBlobFileStoreOptions AzureBlob { get; set; } = new();

    /// <summary>
    /// Largest file accepted, in bytes.
    /// </summary>
    public long MaxFileSizeBytes => Math.Max(1, MaxFileSizeMb) * 1024L * 1024L;

    /// <summary>
    /// Whether files are turned on.
    /// </summary>
    public bool Enabled => !string.Equals(Provider, FileStoreProviders.None, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Names of the file store providers.
/// </summary>
public static class FileStoreProviders
{
    /// <summary>A directory of the API.</summary>
    public const string Local = "Local";

    /// <summary>AWS S3 or an S3-compatible service.</summary>
    public const string S3 = "S3";

    /// <summary>Azure Blob Storage.</summary>
    public const string AzureBlob = "AzureBlob";

    /// <summary>Files are turned off.</summary>
    public const string None = "None";
}

/// <summary>
/// <c>FileStore:Local</c>.
/// </summary>
public class LocalFileStoreOptions
{
    /// <summary>
    /// Directory the files are written to. Relative paths are under the API's content root. Default: <c>data/files</c>.
    /// </summary>
    public string RootPath { get; set; } = "data/files";
}

/// <summary>
/// <c>FileStore:S3</c>. Works with AWS S3 and with S3-compatible services (SeaweedFS, MinIO, Cloudflare R2, ...) through
/// <see cref="ServiceUrl"/> and <see cref="ForcePathStyle"/>.
/// </summary>
public class S3FileStoreOptions
{
    /// <summary>Bucket name. Required.</summary>
    public string Bucket { get; set; }

    /// <summary>AWS region, such as <c>eu-central-1</c>. <c>auto</c> for R2. Default: <c>us-east-1</c>.</summary>
    public string Region { get; set; } = "us-east-1";

    /// <summary>
    /// Endpoint of an S3-compatible service, such as <c>http://seaweedfs:8333</c>. Empty for AWS S3.
    /// </summary>
    public string ServiceUrl { get; set; }

    /// <summary>
    /// Endpoint put into presigned URLs when clients reach the service at another address than the API does, such as a
    /// public host name in front of an internal service. Defaults to <see cref="ServiceUrl"/>.
    /// </summary>
    public string PublicServiceUrl { get; set; }

    /// <summary>
    /// Addresses the bucket in the path (<c>http://host/bucket/key</c>) rather than the host name. Needed by most
    /// S3-compatible services. Default: true when <see cref="ServiceUrl"/> is set.
    /// </summary>
    public bool? ForcePathStyle { get; set; }

    /// <summary>Access key. Empty to use the default AWS credential chain (environment, instance role, ...).</summary>
    public string AccessKey { get; set; }

    /// <summary>Secret key.</summary>
    public string SecretKey { get; set; }

    /// <summary>Creates the bucket at start when it does not exist. Default: false.</summary>
    public bool CreateBucket { get; set; }
}

/// <summary>
/// <c>FileStore:AzureBlob</c>.
/// </summary>
public class AzureBlobFileStoreOptions
{
    /// <summary>
    /// Connection string of the storage account. Presigned (SAS) URLs need a connection string with the account key.
    /// </summary>
    public string ConnectionString { get; set; }

    /// <summary>
    /// Account URL, such as <c>https://account.blob.core.windows.net</c>, used with the default Azure credential when there
    /// is no connection string. URLs are then signed with a user delegation key.
    /// </summary>
    public string ServiceUri { get; set; }

    /// <summary>Container name. Default: <c>milvaion-files</c>.</summary>
    public string Container { get; set; } = "milvaion-files";

    /// <summary>Creates the container at start when it does not exist. Default: false.</summary>
    public bool CreateContainer { get; set; }
}
