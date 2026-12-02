using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Dtos.AiFailureAnalysisDtos;

namespace Milvaion.Application.Features.Ai;

/// <summary>
/// Previews of what a call would send.
/// </summary>
public static class AiPreviews
{
    /// <summary>
    /// The preview of <paramref name="prompt"/> with the connections of the current project that can be picked.
    /// </summary>
    internal static async Task<AiFailureAnalysisPreviewDto> ToPreviewAsync(this UntrustedDataPrompt prompt, IMilvaionDbContextAccessor dbContextAccessor, CancellationToken cancellationToken) => new()
    {
        SystemPrompt = prompt.Instructions,
        Prompt = prompt.Prompt,
        Hash = prompt.Hash,
        Truncated = prompt.Truncated,
        Connections = await dbContextAccessor.GetDbContext()
                                             .Set<AiConnection>()
                                             .AsNoTracking()
                                             .Where(c => c.IsEnabled)
                                             .OrderBy(c => c.Name)
                                             .Select(c => new AiConnectionOptionDto { Id = c.Id, Name = c.Name, Provider = c.Provider, DefaultModel = c.DefaultModel })
                                             .ToListAsync(cancellationToken)
    };
}
