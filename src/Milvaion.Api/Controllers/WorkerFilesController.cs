using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Api.Utils;
using Milvaion.Application.Dtos.FileDtos;
using Milvaion.Application.Interfaces.Files;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Milvaion.Sdk.Models;
using System.Text.Json;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Files for workers, with the worker's API key (<c>WorkerGateway.Connect</c>), whatever transport the worker uses for
/// jobs. A worker asks for a short-lived URL and sends or fetches the bytes there itself, so file contents never pass
/// through the job transport.
/// </summary>
[ApiController]
[Route($"{GlobalConstant.RouteBase}/worker-files")]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth(PermissionCatalog.WorkerGateway.Connect, AuthenticationSchemes = ApiKeyAuthenticationDefaults.AuthenticationScheme)]
public class WorkerFilesController(IFileService files) : ControllerBase
{
    /// <summary>
    /// Creates a file of an occurrence and returns where to PUT its bytes.
    /// </summary>
    [HttpPost("upload-url")]
    public async Task<IActionResult> CreateUploadUrlAsync([FromBody] FileUploadUrlRequest request, CancellationToken cancellationToken)
    {
        var response = await files.CreateUploadUrlAsync(request, new FileUploadTarget
        {
            OccurrenceId = request?.OccurrenceId,
            RetentionDays = request?.RetentionDays,
            WorkerId = request?.WorkerId
        }, cancellationToken);

        return response.IsSuccess ? Json(response.Data) : Error(response.Messages?.FirstOrDefault()?.Message);
    }

    /// <summary>
    /// Confirms an upload.
    /// </summary>
    [HttpPost("complete")]
    public async Task<IActionResult> CompleteAsync([FromBody] FileUploadCompleteRequest request, CancellationToken cancellationToken)
    {
        var response = await files.CompleteUploadAsync(request, cancellationToken);

        if (!response.IsSuccess)
            return Error(response.Messages?.FirstOrDefault()?.Message);

        var file = response.Data;

        return Json(new StoredFileInfo
        {
            Id = file.Id,
            Ref = file.Ref,
            Name = file.Name,
            Size = file.Size,
            ContentType = file.ContentType,
            Checksum = file.Checksum,
            ExpiresAt = file.ExpiresAt
        });
    }

    /// <summary>
    /// Returns where to download a file of the worker's project from, by its ref.
    /// </summary>
    [HttpPost("download-url")]
    public async Task<IActionResult> GetDownloadUrlAsync([FromBody] FileDownloadUrlRequest request, CancellationToken cancellationToken)
    {
        var response = await files.GetDownloadUrlAsync(null, request?.Ref, cancellationToken);

        return response.IsSuccess ? Json(response.Data) : Error(response.Messages?.FirstOrDefault()?.Message, StatusCodes.Status404NotFound);
    }

    // Workers of every language read these answers, so they use the gateway's JSON settings rather than the dashboard's.
    private static ContentResult Json<T>(T value) => new() { Content = JsonSerializer.Serialize(value, GatewayJson.Options), ContentType = "application/json" };

    private static ContentResult Error(string message, int statusCode = StatusCodes.Status400BadRequest)
        => new() { StatusCode = statusCode, Content = JsonSerializer.Serialize(new { message = message ?? "The request failed." }, GatewayJson.Options), ContentType = "application/json" };
}
