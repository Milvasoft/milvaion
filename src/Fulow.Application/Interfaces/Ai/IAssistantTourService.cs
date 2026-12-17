using Fulow.Application.Dtos.AiAssistantDtos;

namespace Fulow.Application.Interfaces.Ai;

/// <summary>
/// Guided tours written live by a model, step by step from the screen the user is on, and what they measured.
/// </summary>
public interface IAssistantTourService
{
    /// <summary>The next step for the screen as it is now; throws <see cref="InvalidOperationException"/> with a message for the user.</summary>
    Task<AssistantTourNextDto> NextAsync(AssistantTourNextRequest request, CancellationToken cancellationToken = default);

    /// <summary>Records how a tour ended.</summary>
    void Finish(AssistantTourFinishRequest request);

    /// <summary>What the tours measured since the server started, per mode.</summary>
    List<AssistantTourModeStatsDto> Stats();
}
