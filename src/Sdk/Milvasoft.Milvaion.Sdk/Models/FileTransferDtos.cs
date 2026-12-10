namespace Milvasoft.Milvaion.Sdk.Models;

/// <summary>
/// Asks the API where to upload a file that a job writes. The answer holds a short-lived URL the worker sends the bytes to
/// directly, then <see cref="FileUploadCompleteRequest"/> makes the file available.
/// </summary>
public class FileUploadUrlRequest
{
    /// <summary>
    /// The occurrence that writes the file. The file is linked to it, and to its workflow run and step when it runs in one.
    /// </summary>
    public Guid? OccurrenceId { get; set; }

    /// <summary>File name, without a directory.</summary>
    public string Name { get; set; }

    /// <summary>MIME type. application/octet-stream when not set.</summary>
    public string ContentType { get; set; }

    /// <summary>Size in bytes when known. Refused when above the API's limit.</summary>
    public long? Size { get; set; }

    /// <summary>
    /// Days to keep the file. The API's default when not set; capped by its maximum. 0 keeps it as long as the API allows.
    /// </summary>
    public int? RetentionDays { get; set; }

    /// <summary>Worker instance that uploads, recorded with the file. Set by the worker SDK.</summary>
    public string WorkerId { get; set; }
}

/// <summary>
/// Where and how to upload a file.
/// </summary>
public class FileUploadUrlResponse
{
    /// <summary>Id of the file record.</summary>
    public Guid FileId { get; set; }

    /// <summary>The file's ref, usable once the upload is complete.</summary>
    public string Ref { get; set; }

    /// <summary>
    /// URL to send the bytes to. Absolute for a storage service; relative to the API's address when the API itself
    /// receives the upload. Holds its own authorization, so it is sent without the API key.
    /// </summary>
    public string UploadUrl { get; set; }

    /// <summary>HTTP method of the upload, PUT.</summary>
    public string Method { get; set; } = "PUT";

    /// <summary>Headers the upload must carry, such as the content type the URL was signed for.</summary>
    public Dictionary<string, string> Headers { get; set; } = [];

    /// <summary>When the URL stops working.</summary>
    public DateTime ExpiresAt { get; set; }
}

/// <summary>
/// Tells the API an upload is done.
/// </summary>
public class FileUploadCompleteRequest
{
    /// <summary>Id from <see cref="FileUploadUrlResponse.FileId"/>.</summary>
    public Guid FileId { get; set; }

    /// <summary>SHA-256 of the content, lower-case hex, when the uploader computed it.</summary>
    public string Checksum { get; set; }
}

/// <summary>
/// Asks the API for a download URL of a file.
/// </summary>
public class FileDownloadUrlRequest
{
    /// <summary>The file's ref (<c>milvaion://...</c>).</summary>
    public string Ref { get; set; }
}

/// <summary>
/// A file record as workers and the dashboard see it.
/// </summary>
public class StoredFileInfo
{
    /// <summary>Id of the file record.</summary>
    public Guid Id { get; set; }

    /// <summary>The file's ref.</summary>
    public string Ref { get; set; }

    /// <summary>File name.</summary>
    public string Name { get; set; }

    /// <summary>Size in bytes.</summary>
    public long Size { get; set; }

    /// <summary>MIME type.</summary>
    public string ContentType { get; set; }

    /// <summary>SHA-256 of the content, lower-case hex, when known.</summary>
    public string Checksum { get; set; }

    /// <summary>When the file is deleted, or null to keep it.</summary>
    public DateTime? ExpiresAt { get; set; }
}

/// <summary>
/// Where to download a file from.
/// </summary>
public class FileDownloadUrlResponse
{
    /// <summary>The file.</summary>
    public StoredFileInfo File { get; set; }

    /// <summary>
    /// URL of the content. Absolute for a storage service; relative to the API's address when the API serves it. Holds
    /// its own authorization, so it is fetched without the API key.
    /// </summary>
    public string Url { get; set; }

    /// <summary>When the URL stops working.</summary>
    public DateTime ExpiresAt { get; set; }
}
