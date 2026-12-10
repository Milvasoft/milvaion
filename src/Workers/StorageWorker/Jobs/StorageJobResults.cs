using System.ComponentModel;

namespace StorageWorker.Jobs;

/// <summary>
/// An object or, in non-recursive listings, a sub-folder.
/// </summary>
public class StorageObjectInfo
{
    /// <summary>
    /// Full object key (or folder prefix).
    /// </summary>
    [Description("Full object key")]
    public string Key { get; set; }

    /// <summary>
    /// Size in bytes.
    /// </summary>
    [Description("Size in bytes")]
    public long Size { get; set; }

    /// <summary>
    /// Entity tag, without quotes.
    /// </summary>
    [Description("Entity tag")]
    public string ETag { get; set; }

    /// <summary>
    /// Last modification time.
    /// </summary>
    [Description("Last modification time")]
    public DateTimeOffset? LastModified { get; set; }

    /// <summary>
    /// Content type when the provider returns it.
    /// </summary>
    [Description("Content type")]
    public string ContentType { get; set; }

    /// <summary>
    /// True for a sub-folder entry of a non-recursive listing.
    /// </summary>
    [Description("True for a sub-folder entry")]
    public bool IsPrefix { get; set; }
}

/// <summary>
/// Result of <see cref="StorageListJob"/>.
/// </summary>
public class StorageListResult
{
    /// <summary>Connection alias used.</summary>
    [Description("Connection alias used")]
    public string Connection { get; set; }

    /// <summary>Bucket listed.</summary>
    [Description("Bucket listed")]
    public string Bucket { get; set; }

    /// <summary>Prefix listed.</summary>
    [Description("Prefix listed")]
    public string Prefix { get; set; }

    /// <summary>Number of entries returned.</summary>
    [Description("Number of entries returned")]
    public int Count { get; set; }

    /// <summary>Sum of the returned objects' sizes.</summary>
    [Description("Total size of the returned objects in bytes")]
    public long TotalSize { get; set; }

    /// <summary>True when more entries matched than were returned.</summary>
    [Description("True when more entries matched than were returned")]
    public bool Truncated { get; set; }

    /// <summary>The entries.</summary>
    [Description("The objects. Map e.g. objects[0].key")]
    public List<StorageObjectInfo> Objects { get; set; } = [];
}

/// <summary>
/// Result of <see cref="StorageUploadJob"/>.
/// </summary>
public class StorageUploadResult
{
    /// <summary>Connection alias used.</summary>
    [Description("Connection alias used")]
    public string Connection { get; set; }

    /// <summary>Bucket written.</summary>
    [Description("Bucket written")]
    public string Bucket { get; set; }

    /// <summary>Key written.</summary>
    [Description("Key written")]
    public string Key { get; set; }

    /// <summary>Bytes uploaded.</summary>
    [Description("Bytes uploaded")]
    public long Size { get; set; }

    /// <summary>Entity tag of the new object.</summary>
    [Description("Entity tag of the new object")]
    public string ETag { get; set; }

    /// <summary>Content type stored.</summary>
    [Description("Content type stored")]
    public string ContentType { get; set; }

    /// <summary>Object URI, for example s3://bucket/key.</summary>
    [Description("Object URI, e.g. s3://bucket/key")]
    public string Uri { get; set; }
}

/// <summary>
/// Result of <see cref="StorageDownloadJob"/>.
/// </summary>
public class StorageDownloadResult
{
    /// <summary>Connection alias used.</summary>
    [Description("Connection alias used")]
    public string Connection { get; set; }

    /// <summary>Bucket read.</summary>
    [Description("Bucket read")]
    public string Bucket { get; set; }

    /// <summary>Key read.</summary>
    [Description("Key read")]
    public string Key { get; set; }

    /// <summary>False when the object did not exist and IgnoreMissing was set.</summary>
    [Description("False when the object did not exist (IgnoreMissing)")]
    public bool Found { get; set; }

    /// <summary>Bytes downloaded.</summary>
    [Description("Bytes downloaded")]
    public long Size { get; set; }

    /// <summary>Entity tag.</summary>
    [Description("Entity tag")]
    public string ETag { get; set; }

    /// <summary>Content type.</summary>
    [Description("Content type")]
    public string ContentType { get; set; }

    /// <summary>Saved file, relative to the working directory, when SaveToFile was set.</summary>
    [Description("Saved file relative to the worker's working directory")]
    public string LocalPath { get; set; }

    /// <summary>Content when ReturnContent was set and the object was small enough.</summary>
    [Description("Inline content (ReturnContent, small objects only)")]
    public string Content { get; set; }

    /// <summary>Encoding of Content.</summary>
    [Description("Encoding of content: Text or Base64")]
    public string ContentEncoding { get; set; }

    /// <summary>True when ReturnContent was set but the object was over the inline limit.</summary>
    [Description("True when the object was too large to return inline")]
    public bool ContentOmitted { get; set; }
}

/// <summary>
/// One copied or moved object.
/// </summary>
public class StorageTransferItem
{
    /// <summary>Source key.</summary>
    [Description("Source key")]
    public string SourceKey { get; set; }

    /// <summary>Destination key.</summary>
    [Description("Destination key")]
    public string DestinationKey { get; set; }

    /// <summary>Size in bytes.</summary>
    [Description("Size in bytes")]
    public long Size { get; set; }
}

/// <summary>
/// Result of <see cref="StorageCopyJob"/> and <see cref="StorageMoveJob"/>.
/// </summary>
public class StorageTransferResult
{
    /// <summary>Copy or Move.</summary>
    [Description("Copy or Move")]
    public string Operation { get; set; }

    /// <summary>Source connection.</summary>
    [Description("Source connection")]
    public string SourceConnection { get; set; }

    /// <summary>Source bucket.</summary>
    [Description("Source bucket")]
    public string SourceBucket { get; set; }

    /// <summary>Destination connection.</summary>
    [Description("Destination connection")]
    public string DestinationConnection { get; set; }

    /// <summary>Destination bucket.</summary>
    [Description("Destination bucket")]
    public string DestinationBucket { get; set; }

    /// <summary>Objects handled.</summary>
    [Description("Number of objects handled")]
    public int Count { get; set; }

    /// <summary>Bytes handled.</summary>
    [Description("Bytes handled")]
    public long TotalSize { get; set; }

    /// <summary>True when the provider copied server-side.</summary>
    [Description("True when the copy ran server-side")]
    public bool ServerSide { get; set; }

    /// <summary>The objects.</summary>
    [Description("The objects handled")]
    public List<StorageTransferItem> Items { get; set; } = [];
}

/// <summary>
/// Result of <see cref="StorageDeleteJob"/>.
/// </summary>
public class StorageDeleteResult
{
    /// <summary>Connection alias used.</summary>
    [Description("Connection alias used")]
    public string Connection { get; set; }

    /// <summary>Bucket.</summary>
    [Description("Bucket")]
    public string Bucket { get; set; }

    /// <summary>Objects deleted, or that would be deleted on a dry run.</summary>
    [Description("Objects deleted (or that would be, on a dry run)")]
    public int Count { get; set; }

    /// <summary>True for a dry run.</summary>
    [Description("True for a dry run")]
    public bool DryRun { get; set; }

    /// <summary>Keys deleted.</summary>
    [Description("Keys deleted")]
    public List<string> Keys { get; set; } = [];
}

/// <summary>
/// Result of <see cref="StoragePresignJob"/>.
/// </summary>
public class StoragePresignResult
{
    /// <summary>The presigned URL. Anyone holding it can use it until it expires.</summary>
    [Description("The presigned URL")]
    public string Url { get; set; }

    /// <summary>HTTP method the URL allows.</summary>
    [Description("HTTP method the URL allows")]
    public string Method { get; set; }

    /// <summary>Expiry time.</summary>
    [Description("Expiry time (UTC)")]
    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>Bucket.</summary>
    [Description("Bucket")]
    public string Bucket { get; set; }

    /// <summary>Key.</summary>
    [Description("Key")]
    public string Key { get; set; }
}
