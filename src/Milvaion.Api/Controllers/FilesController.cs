using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Milvaion.Application.Dtos.FileDtos;
using Milvaion.Application.Interfaces.Files;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Milvaion.Sdk.Models;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Files of the current project: what jobs and workflow steps wrote, and what users uploaded for job data. Files are
/// referenced as <c>milvaion://project/scope/id/name</c>. Reading needs the detail permission of jobs or workflows,
/// uploading the permission to create, change or trigger them, deleting the permission to delete them.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class FilesController(IFileService files, FileUrlSigner signer, IServiceProvider serviceProvider, IOptionsMonitor<FileStoreOptions> options) : ControllerBase
{
    /// <summary>
    /// Lists the files of an occurrence or a workflow run.
    /// </summary>
    [Auth(PermissionCatalog.ScheduledJobManagement.Detail, PermissionCatalog.WorkflowManagement.Detail)]
    [HttpGet]
    public Task<Response<List<StoredFileDto>>> GetFilesAsync([FromQuery] Guid? occurrenceId, [FromQuery] Guid? workflowRunId, CancellationToken cancellation)
        => files.ListAsync(occurrenceId, workflowRunId, cancellation);

    /// <summary>
    /// Gets one file.
    /// </summary>
    [Auth(PermissionCatalog.ScheduledJobManagement.Detail, PermissionCatalog.WorkflowManagement.Detail)]
    [HttpGet("file")]
    public Task<Response<StoredFileDto>> GetFileAsync([FromQuery] Guid fileId, CancellationToken cancellation) => files.GetAsync(fileId, cancellation);

    /// <summary>
    /// Uploads a file (multipart form, field <c>file</c>), for example for a job data field. Optionally linked to an
    /// occurrence or a workflow run. Returns the file with its ref.
    /// </summary>
    [Auth(PermissionCatalog.ScheduledJobManagement.Create, PermissionCatalog.ScheduledJobManagement.Update, PermissionCatalog.ScheduledJobManagement.Trigger,
          PermissionCatalog.WorkflowManagement.Create, PermissionCatalog.WorkflowManagement.Update, PermissionCatalog.WorkflowManagement.Trigger)]
    [HttpPost("upload")]
    [DisableRequestSizeLimit]
    [RequestFormLimits(MultipartBodyLengthLimit = long.MaxValue)]
    public async Task<Response<StoredFileDto>> UploadAsync(IFormFile file,
                                                           [FromForm] Guid? occurrenceId,
                                                           [FromForm] Guid? workflowRunId,
                                                           [FromForm] int? retentionDays,
                                                           CancellationToken cancellation)
    {
        if (file is null)
            return Response<StoredFileDto>.Error(default, "Send the file in a multipart form field named 'file'.");

        await using var content = file.OpenReadStream();

        return await files.UploadAsync(content, file.FileName, file.ContentType, new FileUploadTarget
        {
            OccurrenceId = occurrenceId,
            WorkflowRunId = workflowRunId,
            RetentionDays = retentionDays
        }, cancellation);
    }

    /// <summary>
    /// Starts a direct upload: creates the file and returns a short-lived URL to PUT its bytes to. Call
    /// <c>files/upload/complete</c> afterwards.
    /// </summary>
    [Auth(PermissionCatalog.ScheduledJobManagement.Create, PermissionCatalog.ScheduledJobManagement.Update, PermissionCatalog.ScheduledJobManagement.Trigger,
          PermissionCatalog.WorkflowManagement.Create, PermissionCatalog.WorkflowManagement.Update, PermissionCatalog.WorkflowManagement.Trigger)]
    [HttpPost("upload/url")]
    public Task<Response<FileUploadUrlResponse>> CreateUploadUrlAsync(FileUploadUrlRequest request, CancellationToken cancellation)
        => files.CreateUploadUrlAsync(request, new FileUploadTarget { OccurrenceId = request?.OccurrenceId, RetentionDays = request?.RetentionDays }, cancellation);

    /// <summary>
    /// Completes a direct upload.
    /// </summary>
    [Auth(PermissionCatalog.ScheduledJobManagement.Create, PermissionCatalog.ScheduledJobManagement.Update, PermissionCatalog.ScheduledJobManagement.Trigger,
          PermissionCatalog.WorkflowManagement.Create, PermissionCatalog.WorkflowManagement.Update, PermissionCatalog.WorkflowManagement.Trigger)]
    [HttpPost("upload/complete")]
    public Task<Response<StoredFileDto>> CompleteUploadAsync(FileUploadCompleteRequest request, CancellationToken cancellation)
        => files.CompleteUploadAsync(request, cancellation);

    /// <summary>
    /// A short-lived download URL of a file, by id or ref. The URL needs no sign-in.
    /// </summary>
    [Auth(PermissionCatalog.ScheduledJobManagement.Detail, PermissionCatalog.WorkflowManagement.Detail)]
    [HttpGet("download/url")]
    public Task<Response<FileDownloadUrlResponse>> GetDownloadUrlAsync([FromQuery] Guid? fileId, [FromQuery(Name = "ref")] string fileRef, CancellationToken cancellation)
        => files.GetDownloadUrlAsync(fileId, fileRef, cancellation);

    /// <summary>
    /// Downloads a file: redirects to the storage service when it serves downloads directly, otherwise sends the bytes.
    /// </summary>
    [Auth(PermissionCatalog.ScheduledJobManagement.Detail, PermissionCatalog.WorkflowManagement.Detail)]
    [HttpGet("download")]
    public async Task<IActionResult> DownloadAsync([FromQuery] Guid? fileId, [FromQuery(Name = "ref")] string fileRef, CancellationToken cancellation)
    {
        var url = await files.GetDownloadUrlAsync(fileId, fileRef, cancellation);

        if (!url.IsSuccess || url.Data is null)
            return NotFound(url);

        if (Uri.TryCreate(url.Data.Url, UriKind.Absolute, out var absolute))
            return Redirect(absolute.ToString());

        var (file, content) = await files.OpenAsync(url.Data.File.Id, cancellation);

        if (file is null)
            return NotFound();

        return SendFile(content, file.ContentType, file.Name);
    }

    /// <summary>
    /// Deletes a file and its stored content.
    /// </summary>
    [Auth(PermissionCatalog.ScheduledJobManagement.Delete, PermissionCatalog.WorkflowManagement.Delete)]
    [HttpDelete("file")]
    public Task<Response<Guid>> DeleteFileAsync([FromQuery] Guid fileId, CancellationToken cancellation) => files.DeleteAsync(fileId, cancellation);

    /// <summary>
    /// Sends the content of a signed download URL. The token is the authorization: it names the object and expires.
    /// </summary>
    [AllowAnonymous]
    [HttpGet("blob")]
    public async Task<IActionResult> GetBlobAsync([FromQuery] string token, CancellationToken cancellation)
    {
        var claims = signer.Validate(token, "GET", DateTime.UtcNow);
        var store = serviceProvider.GetService<IFileStore>();

        if (claims is null || store is null)
            return StatusCode(StatusCodes.Status403Forbidden);

        var content = await store.GetAsync(claims.Key, cancellation);

        return content is null ? NotFound() : SendFile(content, claims.ContentType, claims.Name);
    }

    /// <summary>
    /// Receives the content of a signed upload URL. The upload is finished with <c>upload/complete</c>.
    /// </summary>
    [AllowAnonymous]
    [HttpPut("blob")]
    [DisableRequestSizeLimit]
    public async Task<IActionResult> PutBlobAsync([FromQuery] string token, CancellationToken cancellation)
    {
        var claims = signer.Validate(token, "PUT", DateTime.UtcNow);
        var store = serviceProvider.GetService<IFileStore>();

        if (claims is null || store is null)
            return StatusCode(StatusCodes.Status403Forbidden);

        var maxBytes = options.CurrentValue.MaxFileSizeBytes;

        if (Request.ContentLength > maxBytes)
            return StatusCode(StatusCodes.Status413PayloadTooLarge);

        var sizeFeature = HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>();

        if (sizeFeature is { IsReadOnly: false })
            sizeFeature.MaxRequestBodySize = maxBytes;

        try
        {
            await store.PutAsync(claims.Key, Request.Body, claims.ContentType, cancellation);
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            await store.DeleteAsync(claims.Key, CancellationToken.None);

            return StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        return Ok();
    }

    private FileStreamResult SendFile(Stream content, string contentType, string name)
    {
        // Always an attachment and never sniffed: an uploaded HTML or SVG file must not run on the API's origin.
        Response.Headers.ContentDisposition = FileContentDisposition.Attachment(name);
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";

        return File(content, string.IsNullOrEmpty(contentType) ? FileKeys.DefaultContentType : contentType, enableRangeProcessing: content.CanSeek);
    }
}
