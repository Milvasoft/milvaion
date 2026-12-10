namespace StorageWorker.Options;

/// <summary>
/// Configuration options of the Storage Worker.
/// </summary>
public class StorageWorkerOptions
{
    /// <summary>
    /// Configuration section key in appsettings.json.
    /// </summary>
    public const string SectionKey = "StorageWorker";

    /// <summary>
    /// Named storage connections available to jobs. Key is the connection alias (for example "Backups").
    /// </summary>
    public Dictionary<string, StorageConnectionConfig> Connections { get; set; } = [];

    /// <summary>
    /// Folder that local file paths in job data are relative to: Upload reads from it and Download writes into it. Mount a
    /// volume here to share files with other workers. Paths that leave this folder are refused. Default: ./storage_work.
    /// </summary>
    public string WorkingDirectory { get; set; } = "./storage_work";

    /// <summary>
    /// Largest content a job may upload inline from its job data, and largest object a Download job may return inline in its
    /// result. Default: 1 MiB.
    /// </summary>
    public long MaxInlineContentBytes { get; set; } = 1024 * 1024;

    /// <summary>
    /// Most objects one List job can return, whatever its own MaxResults says. Default: 10000.
    /// </summary>
    public int MaxListResults { get; set; } = 10_000;

    /// <summary>
    /// Most objects one Delete, Copy or Move job may touch when it works on a prefix. A job that matches more objects fails
    /// before touching any. Default: 1000.
    /// </summary>
    public int MaxObjectsPerJob { get; set; } = 1000;

    /// <summary>
    /// Longest validity a presigned URL may have, in seconds. Default: 7 days (the S3 and GCS maximum).
    /// </summary>
    public int MaxPresignExpirySeconds { get; set; } = 7 * 24 * 3600;

    /// <summary>
    /// Rules for Upload jobs that fetch their content from a URL.
    /// </summary>
    public StorageUrlSourceOptions UrlSource { get; set; } = new();

    /// <summary>
    /// Gets the configured connection names.
    /// </summary>
    public IReadOnlyList<string> GetConnectionNames() => [.. Connections.Keys];
}

/// <summary>
/// Rules for uploads whose source is a URL.
/// </summary>
public class StorageUrlSourceOptions
{
    /// <summary>
    /// Whether Upload jobs may fetch content from a URL. Default: true.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Host names a URL source may use. Supports a leading wildcard such as "*.example.com". Empty allows any host.
    /// </summary>
    public List<string> AllowedHosts { get; set; } = [];

    /// <summary>
    /// Refuses URL sources that resolve to private, loopback, link-local (cloud metadata) or other internal addresses.
    /// Default: true.
    /// </summary>
    public bool BlockPrivateNetworks { get; set; } = true;

    /// <summary>
    /// Largest download a URL source may produce. Default: 1 GiB.
    /// </summary>
    public long MaxBytes { get; set; } = 1024L * 1024 * 1024;

    /// <summary>
    /// Timeout of the URL download in seconds. Default: 300.
    /// </summary>
    public int TimeoutSeconds { get; set; } = 300;
}

/// <summary>
/// A storage connection.
/// </summary>
public class StorageConnectionConfig
{
    /// <summary>
    /// Storage provider.
    /// </summary>
    public StorageProviderType Provider { get; set; }

    /// <summary>
    /// S3: custom endpoint for MinIO, SeaweedFS, Cloudflare R2, Wasabi, GCS interoperability and the like (for example
    /// http://minio:9000). Empty uses AWS. GCS: custom base URI, for example for an emulator. Azure: not used, see AccountUrl.
    /// </summary>
    public string Endpoint { get; set; }

    /// <summary>
    /// S3: region (for example eu-central-1). Defaults to us-east-1. Custom endpoints usually accept any value.
    /// </summary>
    public string Region { get; set; }

    /// <summary>
    /// S3: use path-style addressing (http://host/bucket/key). Most S3-compatible servers (MinIO, SeaweedFS) need it.
    /// </summary>
    public bool ForcePathStyle { get; set; }

    /// <summary>
    /// S3: access key id. Empty uses the default AWS credential chain (environment, profile, instance role).
    /// </summary>
    public string AccessKey { get; set; }

    /// <summary>
    /// S3: secret access key.
    /// </summary>
    public string SecretKey { get; set; }

    /// <summary>
    /// S3: session token for temporary credentials.
    /// </summary>
    public string SessionToken { get; set; }

    /// <summary>
    /// Azure: storage account connection string. Alternative to AccountUrl with AccountName/AccountKey or SasToken.
    /// </summary>
    public string ConnectionString { get; set; }

    /// <summary>
    /// Azure: blob service URL, for example https://myaccount.blob.core.windows.net.
    /// </summary>
    public string AccountUrl { get; set; }

    /// <summary>
    /// Azure: storage account name (with AccountKey).
    /// </summary>
    public string AccountName { get; set; }

    /// <summary>
    /// Azure: storage account key.
    /// </summary>
    public string AccountKey { get; set; }

    /// <summary>
    /// Azure: SAS token used with AccountUrl. A SAS connection cannot generate presigned URLs.
    /// </summary>
    public string SasToken { get; set; }

    /// <summary>
    /// GCS: service account key JSON. Empty uses application default credentials. Presigned URLs need a service account.
    /// </summary>
    public string ServiceAccountJson { get; set; }

    /// <summary>
    /// GCS: path of a service account key file. Alternative to ServiceAccountJson.
    /// </summary>
    public string ServiceAccountFile { get; set; }

    /// <summary>
    /// GCS: project id. Not needed for object operations.
    /// </summary>
    public string ProjectId { get; set; }

    /// <summary>
    /// Bucket (S3/GCS) or container (Azure) jobs use when they name none.
    /// </summary>
    public string DefaultBucket { get; set; }

    /// <summary>
    /// Buckets jobs may use on this connection. Empty allows any bucket the credentials can reach.
    /// </summary>
    public List<string> AllowedBuckets { get; set; } = [];

    /// <summary>
    /// Refuses every job that writes or deletes through this connection (Upload, Delete, Move, Copy into it, presigned PUT URLs).
    /// Default: false.
    /// </summary>
    public bool ReadOnly { get; set; }

    /// <summary>
    /// Whether job data may replace this connection's credentials (for example with a project secret reference such as
    /// {{secret:s3-secret-key}}). The endpoint always comes from this configuration. Default: true.
    /// </summary>
    public bool AllowJobCredentials { get; set; } = true;
}

/// <summary>
/// Supported storage providers.
/// </summary>
public enum StorageProviderType
{
    /// <summary>
    /// Amazon S3 or any S3-compatible server (MinIO, SeaweedFS, Cloudflare R2, Wasabi, GCS interoperability).
    /// </summary>
    S3,

    /// <summary>
    /// Azure Blob Storage.
    /// </summary>
    AzureBlob,

    /// <summary>
    /// Google Cloud Storage (native API).
    /// </summary>
    GoogleCloudStorage
}
