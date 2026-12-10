using Milvasoft.Milvaion.Sdk.Models;

namespace Milvasoft.Milvaion.Sdk.Worker.Abstractions;

/// <summary>
/// Files of a running job: upload what the job produces, download what its job data references. Files are referenced
/// as <c>milvaion://project/scope/id/name</c>; put the ref of an uploaded file in the job's result so later workflow
/// steps receive it in their step output.
/// </summary>
/// <remarks>
/// The bytes go straight to the storage service (or the API) through short-lived URLs the API hands out, never through
/// the job transport. Needs the API's address and a key with the <c>WorkerGateway.Connect</c> permission: the HTTP and
/// gRPC transport settings, or <c>Worker:Files:ApiBaseUrl</c> and <c>Worker:Files:ApiKey</c> for broker transports.
/// <code>
/// var report = await context.Files.UploadAsync(stream, "report.csv", "text/csv");
/// return JsonSerializer.Serialize(new { report = report.Ref });
///
/// await using var input = await context.Files.DownloadAsync(data.Source);
/// </code>
/// </remarks>
public interface IJobFiles
{
    /// <summary>
    /// Whether files can be used: the API's address and key are configured.
    /// </summary>
    bool IsAvailable { get; }

    /// <summary>
    /// Uploads a stream as a file of this occurrence. A stream that cannot seek is spooled to a temporary file first.
    /// </summary>
    Task<MilvaionFile> UploadAsync(Stream content, string name, string contentType = null, FileUploadOptions options = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Uploads a local file as a file of this occurrence, under its own name unless <paramref name="name"/> is given.
    /// </summary>
    Task<MilvaionFile> UploadFileAsync(string path, string name = null, string contentType = null, FileUploadOptions options = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Opens a file by its ref for reading. Dispose the stream.
    /// </summary>
    Task<Stream> DownloadAsync(string fileRef, CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads a file by its ref to <paramref name="path"/>, or to a new file under the temporary directory, and
    /// returns the path.
    /// </summary>
    Task<string> DownloadToFileAsync(string fileRef, string path = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Downloads every file whose ref appears in <paramref name="text"/> (job data by default) into
    /// <paramref name="directory"/> (a new temporary directory by default) and returns the local path of each ref.
    /// </summary>
    Task<IReadOnlyDictionary<string, string>> ResolveRefsAsync(string text = null, string directory = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// The file behind a ref and a short-lived URL of its content, for passing to another program.
    /// </summary>
    Task<FileDownloadUrlResponse> GetDownloadUrlAsync(string fileRef, CancellationToken cancellationToken = default);
}

/// <summary>
/// Options of an upload.
/// </summary>
public class FileUploadOptions
{
    /// <summary>
    /// Days to keep the file. The API's default when null; 0 keeps it as long as the API allows.
    /// </summary>
    public int? RetentionDays { get; set; }
}

/// <summary>
/// A stored file. Its <see cref="Ref"/> is what job results, step outputs and job data carry; <see cref="ToString"/>
/// returns it too.
/// </summary>
public sealed class MilvaionFile
{
    /// <summary>Id of the file.</summary>
    public Guid Id { get; init; }

    /// <summary>The file's ref, <c>milvaion://project/scope/id/name</c>.</summary>
    public string Ref { get; init; }

    /// <summary>File name.</summary>
    public string Name { get; init; }

    /// <summary>Size in bytes.</summary>
    public long Size { get; init; }

    /// <summary>MIME type.</summary>
    public string ContentType { get; init; }

    /// <summary>SHA-256 of the content, lower-case hex.</summary>
    public string Checksum { get; init; }

    /// <summary>When the file is deleted, or null.</summary>
    public DateTime? ExpiresAt { get; init; }

    /// <summary>The ref.</summary>
    public override string ToString() => Ref;

    internal static MilvaionFile From(StoredFileInfo info) => info is null ? null : new MilvaionFile
    {
        Id = info.Id,
        Ref = info.Ref,
        Name = info.Name,
        Size = info.Size,
        ContentType = info.ContentType,
        Checksum = info.Checksum,
        ExpiresAt = info.ExpiresAt
    };
}
