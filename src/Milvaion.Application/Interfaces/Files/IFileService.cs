using Milvaion.Application.Dtos.FileDtos;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Milvaion.Sdk.Models;

namespace Milvaion.Application.Interfaces.Files;

/// <summary>
/// Files of the current project: records in the database, bytes in the <see cref="IFileStore"/>. Every method works in
/// the request's project; a file of another project is "not found".
/// </summary>
public interface IFileService
{
    /// <summary>Whether files are turned on (<c>FileStore:Provider</c> is not None).</summary>
    bool Enabled { get; }

    /// <summary>Stores a file sent through the API.</summary>
    Task<Response<StoredFileDto>> UploadAsync(Stream content, string name, string contentType, FileUploadTarget target, CancellationToken cancellationToken = default);

    /// <summary>Creates a pending file and the URL to upload its bytes to.</summary>
    Task<Response<FileUploadUrlResponse>> CreateUploadUrlAsync(FileUploadUrlRequest request, FileUploadTarget target, CancellationToken cancellationToken = default);

    /// <summary>Makes a pending file available once its bytes are in the store.</summary>
    Task<Response<StoredFileDto>> CompleteUploadAsync(FileUploadCompleteRequest request, CancellationToken cancellationToken = default);

    /// <summary>A short-lived URL to download a file, by id or ref.</summary>
    Task<Response<FileDownloadUrlResponse>> GetDownloadUrlAsync(Guid? fileId, string fileRef, CancellationToken cancellationToken = default);

    /// <summary>Opens a file's content to send it through the API, with its record; null when there is none.</summary>
    Task<(StoredFileDto File, Stream Content)> OpenAsync(Guid fileId, CancellationToken cancellationToken = default);

    /// <summary>One file.</summary>
    Task<Response<StoredFileDto>> GetAsync(Guid fileId, CancellationToken cancellationToken = default);

    /// <summary>The available files of an occurrence or a workflow run, newest first.</summary>
    Task<Response<List<StoredFileDto>>> ListAsync(Guid? occurrenceId, Guid? workflowRunId, CancellationToken cancellationToken = default);

    /// <summary>Deletes a file and its object.</summary>
    Task<Response<Guid>> DeleteAsync(Guid fileId, CancellationToken cancellationToken = default);

    /// <summary>Removes expired and abandoned files with their objects. Returns how many were removed.</summary>
    Task<int> RemoveExpiredAsync(DateTime now, int batchSize, CancellationToken cancellationToken = default);
}
