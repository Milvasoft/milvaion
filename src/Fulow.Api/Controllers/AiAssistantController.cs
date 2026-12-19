using Asp.Versioning;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Fulow.Application.Features.Ai.Assistant;
using Fulow.Application.Dtos.AiAssistantDtos;
using Fulow.Application.Dtos.AiFailureAnalysisDtos;
using Fulow.Application.Dtos.AiMemoryDtos;
using Fulow.Application.Interfaces.Ai;
using Fulow.Application.Utils.Attributes;
using Fulow.Application.Utils.Projects;
using Milvasoft.Components.Rest.MilvaResponse;
using System.Globalization;
using System.Text.Json;

namespace Fulow.Api.Controllers;

/// <summary>
/// The assistant. Conversations belong to the signed-in user; API keys cannot use it.
/// </summary>
[ApiController]
[Route(GlobalConstant.FullRoute)]
[ApiVersion(GlobalConstant.CurrentApiVersion)]
[ApiExplorerSettings(GroupName = "v1.0")]
[Auth(PermissionCatalog.AiAssistantManagement.Use)]
public class AiAssistantController(IAssistantService assistant, IAssistantMemory memory, IFulowDbContextAccessor dbContextAccessor, IOptions<AssistantOptions> options, IHostApplicationLifetime lifetime, IAssistantTourService tours) : ControllerBase
{
    private const string _signInMessage = "Sign in with a user account to use the assistant.";

    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>
    /// The connections that can be picked, and limits.
    /// </summary>
    [HttpGet("settings")]
    public async Task<Response<AssistantSettingsDto>> GetSettingsAsync(CancellationToken cancellation) => Response<AssistantSettingsDto>.Success(new AssistantSettingsDto
    {
        MaxMessageLength = options.Value.MaxMessageLength,
        Connections = await dbContextAccessor.GetDbContext()
                                             .Set<AiConnection>()
                                             .AsNoTracking()
                                             .Where(c => c.IsEnabled)
                                             .OrderByDescending(c => c.IsDefault)
                                             .ThenBy(c => c.Name)
                                             .Select(c => new AiConnectionOptionDto { Id = c.Id, Name = c.Name, Provider = c.Provider, DefaultModel = c.DefaultModel, IsDefault = c.IsDefault })
                                             .ToListAsync(cancellation)
    });

    /// <summary>
    /// Lists the user's conversations in the current project.
    /// </summary>
    [HttpGet("conversations")]
    public async Task<Response<List<AssistantConversationDto>>> GetConversationsAsync(CancellationToken cancellation)
        => UserId is { } userId
            ? Response<List<AssistantConversationDto>>.Success(await assistant.ListAsync(userId, cancellation))
            : Response<List<AssistantConversationDto>>.Error(default, _signInMessage);

    /// <summary>
    /// Reads one of the user's conversations.
    /// </summary>
    [HttpGet("conversations/conversation")]
    public async Task<Response<AssistantConversationDetailDto>> GetConversationAsync([FromQuery] Guid conversationId, CancellationToken cancellation)
    {
        if (UserId is not { } userId)
            return Response<AssistantConversationDetailDto>.Error(default, _signInMessage);

        var conversation = await assistant.GetAsync(userId, conversationId, cancellation);

        return conversation == null ? Response<AssistantConversationDetailDto>.Error(default, "Conversation not found.") : Response<AssistantConversationDetailDto>.Success(conversation);
    }

    /// <summary>
    /// A file attached to one of the user's conversations.
    /// </summary>
    [HttpGet("conversations/attachment")]
    public async Task<IActionResult> GetAttachmentAsync([FromQuery] Guid conversationId, [FromQuery] Guid attachmentId, CancellationToken cancellation)
    {
        if (UserId is not { } userId)
            return Unauthorized();

        var attachment = await assistant.GetAttachmentAsync(userId, conversationId, attachmentId, cancellation);

        if (attachment == null)
            return NotFound();

        // The type was read from the content when it was attached: an image, a PDF or plain text. Never shown as a page.
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";

        return File(attachment.Data, AssistantAttachments.GoesAsText(attachment.MediaType) ? "text/plain; charset=utf-8" : attachment.MediaType, attachment.Name);
    }

    /// <summary>
    /// Deletes one of the user's conversations with everything in it.
    /// </summary>
    [HttpDelete("conversations/conversation")]
    public async Task<Response<Guid>> DeleteConversationAsync([FromQuery] Guid conversationId, CancellationToken cancellation)
        => UserId is { } userId && await assistant.DeleteAsync(userId, conversationId, cancellation)
            ? Response<Guid>.Success(conversationId)
            : Response<Guid>.Error(conversationId, "Conversation not found.");

    /// <summary>
    /// Stops the assistant working on a conversation.
    /// </summary>
    [HttpPost("conversations/stop")]
    public async Task<Response<Guid>> StopAsync([FromQuery] Guid conversationId, CancellationToken cancellation)
        => UserId is { } userId && await assistant.StopAsync(userId, conversationId, cancellation)
            ? Response<Guid>.Success(conversationId)
            : Response<Guid>.Error(conversationId, "Conversation not found.");

    /// <summary>
    /// Says something and streams the answer as server-sent events. The work goes on when the request ends: the conversation keeps what it does.
    /// </summary>
    [HttpPost("messages")]
    [RequestSizeLimit(32 * 1024 * 1024)]
    public Task SendAsync(AssistantMessageRequest request, CancellationToken cancellation) => StreamAsync(userId => assistant.SendAsync(userId, request, lifetime.ApplicationStopping), cancellation);

    /// <summary>
    /// Confirms or refuses a tool call and streams what follows. The work goes on when the request ends.
    /// </summary>
    [HttpPost("decisions")]
    public Task DecideAsync(AssistantDecisionRequest request, CancellationToken cancellation) => StreamAsync(userId => assistant.DecideAsync(userId, request, lifetime.ApplicationStopping), cancellation);

    /// <summary>
    /// Lists what the assistant remembers: the user's own memories and those of the project.
    /// </summary>
    [HttpGet("memories")]
    public async Task<Response<List<AiMemoryDto>>> GetMemoriesAsync(CancellationToken cancellation)
        => Response<List<AiMemoryDto>>.Success(await memory.ListAsync(UserId, cancellation));

    /// <summary>
    /// Adds or changes a memory. One for the project needs AiAssistantManagement.ManageMemory.
    /// </summary>
    [HttpPost("memories")]
    public async Task<Response<AiMemoryDto>> SaveMemoryAsync(AiMemoryRequest request, CancellationToken cancellation)
    {
        if (request?.ForProject == true ? !CanManageProjectMemory : UserId == null)
            return Response<AiMemoryDto>.Error(default, request?.ForProject == true ? "Changing the project's memories needs the AiAssistantManagement.ManageMemory permission." : _signInMessage);

        var (saved, error) = await memory.SaveAsync(request.ForProject ? null : UserId, request, User.Identity?.Name, cancellationToken: cancellation);

        return saved != null ? Response<AiMemoryDto>.Success(saved) : Response<AiMemoryDto>.Error(default, error);
    }

    /// <summary>
    /// Deletes a memory. One of the project needs AiAssistantManagement.ManageMemory.
    /// </summary>
    [HttpDelete("memories/memory")]
    public async Task<Response<Guid>> DeleteMemoryAsync([FromQuery] Guid id, [FromQuery] bool forProject, CancellationToken cancellation)
    {
        if (forProject ? !CanManageProjectMemory : UserId == null)
            return Response<Guid>.Error(id, forProject ? "Changing the project's memories needs the AiAssistantManagement.ManageMemory permission." : _signInMessage);

        return await memory.ForgetAsync(forProject ? null : UserId, id, cancellation) ? Response<Guid>.Success(id) : Response<Guid>.Error(id, "Memory not found.");
    }

    /// <summary>
    /// The next step of a guided tour, written by the model from the screen the user is on now. It points and explains; it
    /// changes nothing.
    /// </summary>
    [HttpPost("tour/next")]
    public async Task<Response<AssistantTourNextDto>> NextTourStepAsync(AssistantTourNextRequest request, CancellationToken cancellation)
    {
        if (UserId == null)
            return Response<AssistantTourNextDto>.Error(default, _signInMessage);

        try
        {
            return Response<AssistantTourNextDto>.Success(await tours.NextAsync(request, cancellation));
        }
        catch (InvalidOperationException ex)
        {
            return Response<AssistantTourNextDto>.Error(default, ex.Message);
        }
    }

    /// <summary>
    /// Records how a guided tour ended.
    /// </summary>
    [HttpPost("tour/finish")]
    public Response<bool> FinishTour(AssistantTourFinishRequest request)
    {
        if (UserId == null)
            return Response<bool>.Error(false, _signInMessage);

        tours.Finish(request);

        return Response<bool>.Success(true);
    }

    /// <summary>
    /// What the guided tours measured since the server started, per mode (tagged, untagged).
    /// </summary>
    [HttpGet("tour/stats")]
    public Response<List<AssistantTourModeStatsDto>> GetTourStats() => Response<List<AssistantTourModeStatsDto>>.Success(tours.Stats());

    private bool CanManageProjectMemory => User.IsInRole(PermissionCatalog.App.SuperAdmin) || User.IsInRole(PermissionCatalog.AiAssistantManagement.ManageMemory);

    // Only accounts have the claim. The name alone would let an API key pass for the user it shares a name with.
    private int? UserId => int.TryParse(User.FindFirst(FulowClaimTypes.UserId)?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var userId) ? userId : null;

    private async Task StreamAsync(Func<int, IAsyncEnumerable<AssistantEventDto>> events, CancellationToken cancellation)
    {
        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-store";
        // Tells nginx and the like to pass events on as they come.
        Response.Headers["X-Accel-Buffering"] = "no";
        HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        if (UserId is not { } userId)
        {
            await WriteAsync(new AssistantEventDto { Type = "error", Text = _signInMessage }, cancellation);

            return;
        }

        // The reader may leave (a closed tab, another page): the events are read to the end anyway, so the work finishes and is kept.
        var reading = true;

        await foreach (var item in events(userId))
        {
            if (!reading)
                continue;

            try
            {
                await WriteAsync(item, cancellation);
            }
            catch (Exception ex) when (cancellation.IsCancellationRequested || ex is IOException or OperationCanceledException)
            {
                reading = false;
            }
        }
    }

    private async Task WriteAsync(AssistantEventDto item, CancellationToken cancellation)
    {
        await Response.WriteAsync($"data: {JsonSerializer.Serialize(item, _jsonOptions)}\n\n", cancellation);
        await Response.Body.FlushAsync(cancellation);
    }
}
