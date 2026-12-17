using Fulow.Application.Dtos.AiAssistantDtos;

namespace Fulow.Application.Interfaces.Ai;

/// <summary>
/// Conversations with the assistant.
/// </summary>
/// <remarks>
/// Everything belongs to the signed-in user and the project of the request. Tools run as that user. Nothing a model, a tool
/// result, a log or job data says can confirm a call or change which tools need a confirmation.
/// </remarks>
public interface IAssistantService
{
    /// <summary>Lists the user's conversations in the project, newest first.</summary>
    Task<List<AssistantConversationDto>> ListAsync(int userId, CancellationToken cancellationToken = default);

    /// <summary>Reads a conversation. Null when the user has none with that id.</summary>
    Task<AssistantConversationDetailDto> GetAsync(int userId, Guid conversationId, CancellationToken cancellationToken = default);

    /// <summary>Deletes a conversation with everything in it.</summary>
    Task<bool> DeleteAsync(int userId, Guid conversationId, CancellationToken cancellationToken = default);

    /// <summary>Stops the work on a conversation, wherever it runs.</summary>
    Task<bool> StopAsync(int userId, Guid conversationId, CancellationToken cancellationToken = default);

    /// <summary>A file attached to one of the user's conversations, with its content; null when there is none.</summary>
    Task<Fulow.Domain.AiConversationAttachment> GetAttachmentAsync(int userId, Guid conversationId, Guid attachmentId, CancellationToken cancellationToken = default);

    /// <summary>Says something and streams what happens.</summary>
    IAsyncEnumerable<AssistantEventDto> SendAsync(int userId, AssistantMessageRequest request, CancellationToken cancellationToken = default);

    /// <summary>Confirms or refuses one call and streams what happens.</summary>
    IAsyncEnumerable<AssistantEventDto> DecideAsync(int userId, AssistantDecisionRequest request, CancellationToken cancellationToken = default);
}
