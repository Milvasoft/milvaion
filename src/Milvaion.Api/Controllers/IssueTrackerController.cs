using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Milvaion.Application.Dtos.IssueTrackerDtos;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Utils.Attributes;
using Milvasoft.Components.Rest.MilvaResponse;

namespace Milvaion.Api.Controllers;

/// <summary>
/// Jira issues of failed executions: the project's setting, opening an issue, and the webhook Jira calls when an issue
/// changes.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth]
public class IssueTrackerController(IIssueTracker issueTracker) : ControllerBase
{
    /// <summary>Most bytes of a Jira webhook delivery that are read.</summary>
    private const int MaxWebhookBytes = 1024 * 1024;

    /// <summary>
    /// The Jira setting of the current project.
    /// </summary>
    [Auth(PermissionCatalog.FailedOccurrenceManagement.List)]
    [HttpGet("setting")]
    public async Task<Response<IssueTrackerSettingDto>> GetSettingAsync(CancellationToken cancellation)
        => Response<IssueTrackerSettingDto>.Success(await issueTracker.GetSettingAsync(cancellation));

    /// <summary>
    /// Saves the Jira setting of the current project. It chooses the connection whose token is sent to Jira, so it needs
    /// ConnectorManagement.Update, like changing a connection.
    /// </summary>
    [Auth(PermissionCatalog.ConnectorManagement.Update)]
    [HttpPut("setting")]
    public async Task<Response<IssueTrackerSettingDto>> SaveSettingAsync(IssueTrackerSettingDto setting, CancellationToken cancellation)
    {
        try
        {
            return Response<IssueTrackerSettingDto>.Success(await issueTracker.SaveSettingAsync(setting, cancellation));
        }
        catch (IssueTrackerException ex)
        {
            return Response<IssueTrackerSettingDto>.Error(default, ex.Message);
        }
    }

    /// <summary>
    /// The transitions an issue can make, to choose the one that closes issues.
    /// </summary>
    [Auth(PermissionCatalog.FailedOccurrenceManagement.Update)]
    [HttpGet("transitions")]
    public async Task<Response<List<IssueTransitionDto>>> ListTransitionsAsync([FromQuery] string issue, CancellationToken cancellation)
    {
        try
        {
            return Response<List<IssueTransitionDto>>.Success(await issueTracker.ListTransitionsAsync(issue, cancellation));
        }
        catch (IssueTrackerException ex)
        {
            return Response<List<IssueTransitionDto>>.Error(default, ex.Message);
        }
    }

    /// <summary>
    /// The Jira issues of failed executions of the current project.
    /// </summary>
    [Auth(PermissionCatalog.FailedOccurrenceManagement.List)]
    [HttpPost("issues")]
    public async Task<Response<List<FailureIssueDto>>> GetIssuesAsync([FromBody] List<Guid> failedOccurrenceIds, CancellationToken cancellation)
        => Response<List<FailureIssueDto>>.Success(await issueTracker.GetIssuesAsync([.. (failedOccurrenceIds ?? []).Take(500)], cancellation));

    /// <summary>
    /// Opens the Jira issue of a failed execution, or comments on the open issue of its job. Waits for Jira.
    /// </summary>
    [Auth(PermissionCatalog.FailedOccurrenceManagement.Update)]
    [HttpPost("issues/{failedOccurrenceId:guid}")]
    public async Task<Response<FailureIssueDto>> OpenAsync(Guid failedOccurrenceId, CancellationToken cancellation)
    {
        try
        {
            return Response<FailureIssueDto>.Success(await issueTracker.OpenAsync(failedOccurrenceId, cancellation));
        }
        catch (IssueTrackerException ex)
        {
            return Response<FailureIssueDto>.Error(default, ex.Message);
        }
    }

    /// <summary>
    /// Called by Jira when an issue changes. Signed with the project's webhook secret (X-Hub-Signature). When the issue
    /// reaches a done status, the failures on it are resolved. Answers 401 to an unknown project or a bad signature, so
    /// nobody can tell which projects exist.
    /// </summary>
    [AllowAnonymous]
    [HttpPost("jira/{projectSlug}/hook")]
    [RequestSizeLimit(MaxWebhookBytes)]
    public async Task<IActionResult> JiraWebhookAsync(string projectSlug, CancellationToken cancellation)
    {
        using var buffer = new MemoryStream();

        await Request.Body.CopyToAsync(buffer, cancellation);

        if (buffer.Length > MaxWebhookBytes)
            return StatusCode(StatusCodes.Status413PayloadTooLarge);

        var resolved = await issueTracker.HandleWebhookAsync(projectSlug, Request.Headers["X-Hub-Signature"].ToString(), buffer.ToArray(), cancellation);

        return resolved == null ? Unauthorized() : Ok(new { resolved });
    }
}
