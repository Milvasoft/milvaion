using Fulow.Application.Dtos.AiMemoryDtos;

namespace Fulow.Application.Interfaces.Ai;

/// <summary>
/// What the assistant remembers in the current project: the memories of one user and those for everybody.
/// </summary>
public interface IAssistantMemory
{
    /// <summary>The memories that match a query best, personal ones first on a tie. Marks them as used.</summary>
    /// <param name="userId">The user whose personal memories are searched too; null for project memories only.</param>
    /// <param name="query">Words to look for.</param>
    /// <param name="max">Most memories to return.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<List<AiMemoryDto>> SearchAsync(int? userId, string query, int max, CancellationToken cancellationToken = default);

    /// <summary>The memories used or changed most recently, for the start of a conversation.</summary>
    Task<List<AiMemoryDto>> RecentAsync(int? userId, int max, CancellationToken cancellationToken = default);

    /// <summary>All memories a user can see: their own and the project's, newest first.</summary>
    Task<List<AiMemoryDto>> ListAsync(int? userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Saves a memory, or changes one. A memory with the same text in the same place is changed instead of added twice.
    /// </summary>
    /// <param name="userId">The user it belongs to; null for the project.</param>
    /// <param name="request">What to save.</param>
    /// <param name="savedBy">Who saved it, for the list.</param>
    /// <param name="conversationId">The conversation it was saved in, if any.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The memory, or an error message.</returns>
    Task<(AiMemoryDto Memory, string Error)> SaveAsync(int? userId, AiMemoryRequest request, string savedBy, Guid? conversationId = null, CancellationToken cancellationToken = default);

    /// <summary>Deletes a memory of the user, or of the project when <paramref name="userId"/> is null.</summary>
    Task<bool> ForgetAsync(int? userId, Guid id, CancellationToken cancellationToken = default);
}
