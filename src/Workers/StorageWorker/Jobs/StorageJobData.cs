using Milvasoft.Milvaion.Sdk.Worker.Attributes;
using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace StorageWorker.Jobs;

/// <summary>
/// Configuration key of the connection aliases offered in job forms.
/// </summary>
public static class StorageConfigKeys
{
    /// <summary>
    /// Dynamic enum key of the connection aliases.
    /// </summary>
    public const string Connections = "StorageWorker:Connections";
}

/// <summary>
/// Credentials that replace those of the configured connection for one job. Use project secret references such as
/// {{secret:s3-secret-key}}, never literal values. Only the fields of the connection's provider are read.
/// </summary>
public class StorageCredentials
{
    /// <summary>
    /// S3 access key id.
    /// </summary>
    [Description("S3: access key id. Use a secret reference like {{secret:s3-access-key}}")]
    public string AccessKey { get; set; }

    /// <summary>
    /// S3 secret access key.
    /// </summary>
    [Description("S3: secret access key. Use a secret reference like {{secret:s3-secret-key}}")]
    public string SecretKey { get; set; }

    /// <summary>
    /// S3 session token.
    /// </summary>
    [Description("S3: session token for temporary credentials")]
    public string SessionToken { get; set; }

    /// <summary>
    /// Azure storage connection string.
    /// </summary>
    [Description("Azure: storage account connection string")]
    public string ConnectionString { get; set; }

    /// <summary>
    /// Azure storage account key (account name comes from the connection).
    /// </summary>
    [Description("Azure: storage account key")]
    public string AccountKey { get; set; }

    /// <summary>
    /// Azure SAS token.
    /// </summary>
    [Description("Azure: SAS token")]
    public string SasToken { get; set; }

    /// <summary>
    /// GCS service account key JSON.
    /// </summary>
    [Description("GCS: service account key JSON")]
    public string ServiceAccountJson { get; set; }
}

/// <summary>
/// Fields every storage job has: the connection, the bucket and optional credentials.
/// </summary>
public abstract class StorageJobDataBase
{
    /// <summary>
    /// Connection alias from the worker configuration (StorageWorker:Connections).
    /// </summary>
    [Required]
    [Description("Storage connection alias (configured in the worker's appsettings.json)")]
    [DynamicEnum(StorageConfigKeys.Connections)]
    public string Connection { get; set; }

    /// <summary>
    /// Bucket (S3, GCS) or container (Azure). Empty uses the connection's DefaultBucket.
    /// </summary>
    [Description("Bucket (S3/GCS) or container (Azure). Empty uses the connection's default bucket")]
    public string Bucket { get; set; }

    /// <summary>
    /// Optional credentials that replace the connection's for this job.
    /// </summary>
    [Description("Optional credentials replacing the connection's. Use secret references like {{secret:name}}")]
    public StorageCredentials Credentials { get; set; }
}

/// <summary>
/// Job data of <see cref="StorageListJob"/>.
/// </summary>
public class StorageListJobData : StorageJobDataBase
{
    /// <summary>
    /// Key prefix to list under, for example "reports/2026/". Empty lists the whole bucket.
    /// </summary>
    [Description("Key prefix to list under, e.g. reports/2026/. Empty lists the whole bucket")]
    public string Prefix { get; set; }

    /// <summary>
    /// Glob the part of the key after Prefix must match: * (no slash), ** (anything), ? and {a,b}. Example: **/*.csv.
    /// </summary>
    [Description("Glob matched against the key after the prefix: * (within a folder), ** (any depth), ?, {a,b}. e.g. **/*.csv")]
    public string Glob { get; set; }

    /// <summary>
    /// Whether to list objects in sub-folders of the prefix too.
    /// </summary>
    [DefaultValue(true)]
    [Description("Include objects in sub-folders of the prefix")]
    public bool Recursive { get; set; } = true;

    /// <summary>
    /// Non-recursive listings only: also return the sub-folders (common prefixes) as entries with IsPrefix true.
    /// </summary>
    [DefaultValue(false)]
    [Description("Non-recursive only: also return sub-folders as entries with isPrefix = true")]
    public bool IncludePrefixes { get; set; }

    /// <summary>
    /// Most entries to return. Capped by the worker's MaxListResults.
    /// </summary>
    [DefaultValue(1000)]
    [Description("Maximum entries to return (capped by the worker)")]
    public int MaxResults { get; set; } = 1000;
}

/// <summary>
/// Where an upload's content comes from.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum UploadSource
{
    /// <summary>
    /// The Content field of the job data.
    /// </summary>
    Content,

    /// <summary>
    /// A URL the worker downloads.
    /// </summary>
    Url,

    /// <summary>
    /// A file in the worker's working directory.
    /// </summary>
    LocalFile
}

/// <summary>
/// How inline content is written in job data and results.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InlineContentEncoding
{
    /// <summary>
    /// UTF-8 text.
    /// </summary>
    Text,

    /// <summary>
    /// Base64 of the raw bytes.
    /// </summary>
    Base64
}

/// <summary>
/// Job data of <see cref="StorageUploadJob"/>.
/// </summary>
public class StorageUploadJobData : StorageJobDataBase
{
    /// <summary>
    /// Object key to write, for example "exports/2026-12-10/orders.csv".
    /// </summary>
    [Required]
    [Description("Object key to write, e.g. exports/orders.csv")]
    public string Key { get; set; }

    /// <summary>
    /// Where the content comes from.
    /// </summary>
    [DefaultValue(UploadSource.Content)]
    [Description("Content source: Content (inline), Url (downloaded by the worker) or LocalFile (worker working directory)")]
    public UploadSource Source { get; set; } = UploadSource.Content;

    /// <summary>
    /// Inline content when Source is Content. Size-capped by the worker's MaxInlineContentBytes.
    /// </summary>
    [Description("Inline content (Source = Content)")]
    [CodeEditor(EditorKinds.Text)]
    public string Content { get; set; }

    /// <summary>
    /// Encoding of Content.
    /// </summary>
    [DefaultValue(InlineContentEncoding.Text)]
    [Description("Encoding of Content: Text (UTF-8) or Base64")]
    public InlineContentEncoding ContentEncoding { get; set; } = InlineContentEncoding.Text;

    /// <summary>
    /// URL to download when Source is Url (http or https).
    /// </summary>
    [Description("URL to download (Source = Url)")]
    public string Url { get; set; }

    /// <summary>
    /// Request headers for the URL download, for example an Authorization header with a secret reference.
    /// </summary>
    [Description("Headers for the URL download, e.g. { \"Authorization\": \"Bearer {{secret:token}}\" }")]
    public Dictionary<string, string> UrlHeaders { get; set; }

    /// <summary>
    /// File path relative to the worker's working directory when Source is LocalFile.
    /// </summary>
    [Description("File path relative to the worker's working directory (Source = LocalFile)")]
    public string LocalPath { get; set; }

    /// <summary>
    /// Delete the local file after a successful upload (Source = LocalFile).
    /// </summary>
    [DefaultValue(false)]
    [Description("Delete the local file after a successful upload (Source = LocalFile)")]
    public bool DeleteLocalFile { get; set; }

    /// <summary>
    /// Content type. Empty guesses it from the key's extension.
    /// </summary>
    [Description("Content type, e.g. text/csv. Empty guesses from the key's extension")]
    public string ContentType { get; set; }

    /// <summary>
    /// User metadata stored with the object.
    /// </summary>
    [Description("User metadata stored with the object")]
    public Dictionary<string, string> Metadata { get; set; }

    /// <summary>
    /// Whether an existing object may be replaced. When false the job fails if the key exists.
    /// </summary>
    [DefaultValue(true)]
    [Description("Replace an existing object. When false the job fails if the key exists")]
    public bool Overwrite { get; set; } = true;
}

/// <summary>
/// Job data of <see cref="StorageDownloadJob"/>.
/// </summary>
public class StorageDownloadJobData : StorageJobDataBase
{
    /// <summary>
    /// Object key to read.
    /// </summary>
    [Required]
    [Description("Object key to download")]
    public string Key { get; set; }

    /// <summary>
    /// Whether to write the object into the worker's working directory.
    /// </summary>
    [DefaultValue(true)]
    [Description("Save the object into the worker's working directory")]
    public bool SaveToFile { get; set; } = true;

    /// <summary>
    /// File path relative to the working directory. Empty uses the key.
    /// </summary>
    [Description("Target path relative to the worker's working directory. Empty uses the key")]
    public string LocalPath { get; set; }

    /// <summary>
    /// Whether to return the content inline in the result. Objects over the worker's MaxInlineContentBytes are not returned.
    /// </summary>
    [DefaultValue(false)]
    [Description("Return the content in the result (small objects only, capped by the worker)")]
    public bool ReturnContent { get; set; }

    /// <summary>
    /// Encoding of the returned content.
    /// </summary>
    [DefaultValue(InlineContentEncoding.Text)]
    [Description("Encoding of the returned content: Text (UTF-8) or Base64")]
    public InlineContentEncoding ContentEncoding { get; set; } = InlineContentEncoding.Text;

    /// <summary>
    /// Whether a missing object ends the job successfully with Found = false instead of failing it.
    /// </summary>
    [DefaultValue(false)]
    [Description("Succeed with found = false when the object does not exist instead of failing")]
    public bool IgnoreMissing { get; set; }
}

/// <summary>
/// One side of a copy or move: connection, bucket and a key or a prefix.
/// </summary>
public class StorageLocation
{
    /// <summary>
    /// Connection alias. Empty on the destination uses the source's connection.
    /// </summary>
    [Description("Storage connection alias. Empty on the destination uses the source's")]
    [DynamicEnum(StorageConfigKeys.Connections)]
    public string Connection { get; set; }

    /// <summary>
    /// Bucket or container. Empty uses the connection's DefaultBucket.
    /// </summary>
    [Description("Bucket or container. Empty uses the connection's default bucket")]
    public string Bucket { get; set; }

    /// <summary>
    /// Object key: copies one object. Leave empty and set Prefix to copy many.
    /// </summary>
    [Description("Object key (single object). Leave empty and use Prefix for many")]
    public string Key { get; set; }

    /// <summary>
    /// Key prefix: copies every matching object under it, keeping the part of the key after the prefix.
    /// </summary>
    [Description("Key prefix (many objects). The part of the key after the prefix is kept")]
    public string Prefix { get; set; }

    /// <summary>
    /// Optional credentials that replace the connection's.
    /// </summary>
    [Description("Optional credentials replacing the connection's. Use secret references like {{secret:name}}")]
    public StorageCredentials Credentials { get; set; }
}

/// <summary>
/// Job data of <see cref="StorageCopyJob"/>.
/// </summary>
public class StorageCopyJobData
{
    /// <summary>
    /// What to copy.
    /// </summary>
    [Required]
    [Description("Source: connection, bucket and a key or a prefix")]
    public StorageLocation Source { get; set; }

    /// <summary>
    /// Where to copy to. With a source key, Key names the target object (empty keeps the source key, a value ending in /
    /// puts the object's file name under it). With a source prefix, Prefix is where the objects go.
    /// </summary>
    [Required]
    [Description("Destination: connection (empty = source's), bucket and a key or a prefix")]
    public StorageLocation Destination { get; set; }

    /// <summary>
    /// Prefix mode: glob the part of the key after the source prefix must match.
    /// </summary>
    [Description("Prefix mode: glob matched against the key after the source prefix, e.g. **/*.parquet")]
    public string Glob { get; set; }

    /// <summary>
    /// Prefix mode: include objects in sub-folders.
    /// </summary>
    [DefaultValue(true)]
    [Description("Prefix mode: include objects in sub-folders")]
    public bool Recursive { get; set; } = true;

    /// <summary>
    /// Whether existing destination objects may be replaced.
    /// </summary>
    [DefaultValue(true)]
    [Description("Replace existing destination objects. When false the job fails on the first existing one")]
    public bool Overwrite { get; set; } = true;

    /// <summary>
    /// Prefix mode: most objects the job may handle. If more match, the job fails before copying any.
    /// </summary>
    [DefaultValue(100)]
    [Description("Prefix mode: maximum objects. If more match, nothing is copied (capped by the worker)")]
    public int MaxObjects { get; set; } = 100;
}

/// <summary>
/// Job data of <see cref="StorageMoveJob"/>: a copy whose source objects are deleted once copied.
/// </summary>
public class StorageMoveJobData : StorageCopyJobData
{
}

/// <summary>
/// Job data of <see cref="StorageDeleteJob"/>.
/// </summary>
public class StorageDeleteJobData : StorageJobDataBase
{
    /// <summary>
    /// Key of the single object to delete. Leave empty and set Prefix to delete many.
    /// </summary>
    [Description("Key of a single object to delete. Leave empty and use Prefix for many")]
    public string Key { get; set; }

    /// <summary>
    /// Prefix whose objects are deleted. Needs ConfirmDelete.
    /// </summary>
    [Description("Delete every matching object under this prefix (needs ConfirmDelete)")]
    public string Prefix { get; set; }

    /// <summary>
    /// Prefix mode: glob the part of the key after the prefix must match.
    /// </summary>
    [Description("Prefix mode: glob matched against the key after the prefix, e.g. *.tmp")]
    public string Glob { get; set; }

    /// <summary>
    /// Prefix mode: include objects in sub-folders.
    /// </summary>
    [DefaultValue(true)]
    [Description("Prefix mode: include objects in sub-folders")]
    public bool Recursive { get; set; } = true;

    /// <summary>
    /// Must be true for prefix deletes.
    /// </summary>
    [DefaultValue(false)]
    [Description("Required for prefix deletes: confirms that many objects may be deleted")]
    public bool ConfirmDelete { get; set; }

    /// <summary>
    /// Prefix mode: most objects the job may delete. If more match, the job fails before deleting any.
    /// </summary>
    [DefaultValue(100)]
    [Description("Prefix mode: maximum objects. If more match, nothing is deleted (capped by the worker)")]
    public int MaxObjects { get; set; } = 100;

    /// <summary>
    /// Allows an empty prefix, which deletes from the whole bucket.
    /// </summary>
    [DefaultValue(false)]
    [Description("Allow an empty prefix (delete from the whole bucket)")]
    public bool AllowEntireBucket { get; set; }

    /// <summary>
    /// Only report what would be deleted.
    /// </summary>
    [DefaultValue(false)]
    [Description("Only list what would be deleted")]
    public bool DryRun { get; set; }

    /// <summary>
    /// Single key mode: fail when the object does not exist.
    /// </summary>
    [DefaultValue(false)]
    [Description("Single key: fail when the object does not exist")]
    public bool FailIfMissing { get; set; }
}

/// <summary>
/// HTTP method a presigned URL allows.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum PresignMethod
{
    /// <summary>
    /// Download the object.
    /// </summary>
    Get,

    /// <summary>
    /// Upload the object.
    /// </summary>
    Put
}

/// <summary>
/// Job data of <see cref="StoragePresignJob"/>.
/// </summary>
public class StoragePresignJobData : StorageJobDataBase
{
    /// <summary>
    /// Object key the URL is for.
    /// </summary>
    [Required]
    [Description("Object key the URL is for")]
    public string Key { get; set; }

    /// <summary>
    /// What the URL allows.
    /// </summary>
    [DefaultValue(PresignMethod.Get)]
    [Description("Get (download) or Put (upload)")]
    public PresignMethod Method { get; set; } = PresignMethod.Get;

    /// <summary>
    /// Validity in seconds. Capped by the worker's MaxPresignExpirySeconds.
    /// </summary>
    [DefaultValue(3600)]
    [Description("Validity in seconds (capped by the worker)")]
    public int ExpirySeconds { get; set; } = 3600;

    /// <summary>
    /// Put only (S3): content type the uploader must send.
    /// </summary>
    [Description("Put only (S3): content type the uploader must send")]
    public string ContentType { get; set; }
}
