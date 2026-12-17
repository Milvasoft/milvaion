using Fulow.Application.Audit;
using Fulow.Application.Dtos.AiMemoryDtos;
using Fulow.Application.Features.Ai;
using Fulow.Application.Features.Ai.Assistant;
using Fulow.Application.Interfaces;
using Fulow.Application.Interfaces.Ai;
using Fulow.Application.Utils.Projects;
using Fulow.Domain;
using Microsoft.EntityFrameworkCore;

namespace Fulow.Infrastructure.Services.Ai;

/// <inheritdoc cref="IAssistantMemory"/>
public class AssistantMemory(IFulowDbContextAccessor dbContextAccessor, IProjectContext projectContext, ProjectSecretMasking masking, IAuditTrail audit) : IAssistantMemory
{
    /// <summary>Most personal memories of one user in a project.</summary>
    public const int MaxPersonal = 200;

    /// <summary>Most memories for everybody in a project.</summary>
    public const int MaxProject = 500;

    private DbContext Db => (DbContext)dbContextAccessor.GetDbContext();

    // A user's own memories and the project's; never another user's.
    private IQueryable<AiMemory> Visible(int? userId) => Db.Set<AiMemory>().Where(m => m.ProjectId == projectContext.ProjectId && (m.UserId == null || (userId != null && m.UserId == userId)));

    /// <inheritdoc/>
    public async Task<List<AiMemoryDto>> SearchAsync(int? userId, string query, int max, CancellationToken cancellationToken = default)
    {
        var words = AssistantText.Words(query);

        if (words.Count == 0)
            return [];

        var memories = await Visible(userId).AsNoTracking().OrderByDescending(m => m.UpdatedAt).Take(MaxPersonal + MaxProject).ToListAsync(cancellationToken);

        var found = memories.Select(m => (Memory: m, Score: words.Sum(w => 3 * AssistantText.Count(m.Topic, w) + AssistantText.Count(m.Text, w))))
                            .Where(s => s.Score > 0)
                            .OrderByDescending(s => s.Score)
                            .ThenBy(s => s.Memory.UserId == null)
                            .ThenByDescending(s => s.Memory.UpdatedAt)
                            .Take(Math.Max(1, max))
                            .Select(s => s.Memory)
                            .ToList();

        if (found.Count > 0)
        {
            var ids = found.Select(m => m.Id).ToList();
            var now = DateTime.UtcNow;

            await Db.Set<AiMemory>().Where(m => ids.Contains(m.Id)).ExecuteUpdateAsync(s => s.SetProperty(m => m.LastUsedAt, now), cancellationToken);
        }

        return [.. found.Select(ToDto)];
    }

    /// <inheritdoc/>
    public async Task<List<AiMemoryDto>> RecentAsync(int? userId, int max, CancellationToken cancellationToken = default)
        => [.. (await Visible(userId).AsNoTracking()
                                     .OrderByDescending(m => m.LastUsedAt ?? m.UpdatedAt)
                                     .ThenBy(m => m.Id)
                                     .Take(Math.Max(0, max))
                                     .ToListAsync(cancellationToken)).Select(ToDto)];

    /// <inheritdoc/>
    public async Task<List<AiMemoryDto>> ListAsync(int? userId, CancellationToken cancellationToken = default)
        => [.. (await Visible(userId).AsNoTracking().OrderByDescending(m => m.UpdatedAt).ToListAsync(cancellationToken)).Select(ToDto)];

    /// <inheritdoc/>
    public async Task<(AiMemoryDto Memory, string Error)> SaveAsync(int? userId, AiMemoryRequest request, string savedBy, Guid? conversationId = null, CancellationToken cancellationToken = default)
    {
        var text = request?.Text?.Trim();
        var topic = request?.Topic?.Trim();

        if (string.IsNullOrEmpty(text))
            return (null, "Write what to remember.");

        if (text.Length > AiMemory.MaxTextLength)
            return (null, $"A memory may be at most {AiMemory.MaxTextLength} characters. Keep one fact per memory.");

        if (topic?.Length > 100)
            topic = topic[..100];

        // A secret value said in a conversation is not kept in a memory that comes back in every conversation.
        await masking.LearnAsync(projectContext.ProjectId, text, cancellationToken);
        text = masking.Mask(text);

        var set = Db.Set<AiMemory>();
        var now = DateTime.UtcNow;
        AiMemory memory;

        if (request.Id is { } id)
        {
            memory = await set.AsTracking().FirstOrDefaultAsync(m => m.Id == id && m.ProjectId == projectContext.ProjectId && m.UserId == userId, cancellationToken);

            if (memory == null)
                return (null, "Memory not found.");
        }
        else
        {
            memory = await set.AsTracking().FirstOrDefaultAsync(m => m.ProjectId == projectContext.ProjectId && m.UserId == userId && m.Text == text, cancellationToken);

            if (memory == null)
            {
                var count = await set.CountAsync(m => m.ProjectId == projectContext.ProjectId && m.UserId == userId, cancellationToken);
                var limit = userId == null ? MaxProject : MaxPersonal;

                if (count >= limit)
                    return (null, $"There are already {limit} memories here. Forget some first.");

                memory = new AiMemory { Id = Guid.CreateVersion7(), ProjectId = projectContext.ProjectId, UserId = userId, CreatedAt = now, ConversationId = conversationId };
                set.Add(memory);
            }
        }

        memory.Text = text;
        memory.Topic = string.IsNullOrEmpty(topic) ? null : topic;
        memory.SavedBy = savedBy?.Length > 200 ? savedBy[..200] : savedBy;
        memory.UpdatedAt = now;

        await Db.SaveChangesAsync(cancellationToken);

        // Who changed what the assistant remembers: the user on the page, or the assistant in a conversation.
        await audit.RecordAsync(new AuditRecord { Activity = UserActivity.SaveAiMemory, TargetId = memory.Id.ToString(), Request = new { scope = userId == null ? "project" : "personal", memory.Topic, memory.Text, ConversationId = conversationId } }, CancellationToken.None);

        return (ToDto(memory), null);
    }

    /// <inheritdoc/>
    public async Task<bool> ForgetAsync(int? userId, Guid id, CancellationToken cancellationToken = default)
    {
        var forgotten = await Db.Set<AiMemory>().Where(m => m.Id == id && m.ProjectId == projectContext.ProjectId && m.UserId == userId).ExecuteDeleteAsync(cancellationToken) > 0;

        if (forgotten)
            await audit.RecordAsync(new AuditRecord { Activity = UserActivity.DeleteAiMemory, TargetId = id.ToString(), Request = new { scope = userId == null ? "project" : "personal" } }, CancellationToken.None);

        return forgotten;
    }

    private static AiMemoryDto ToDto(AiMemory m) => new()
    {
        Id = m.Id,
        ForProject = m.UserId == null,
        Topic = m.Topic,
        Text = m.Text,
        SavedBy = m.SavedBy,
        CreatedAt = m.CreatedAt,
        UpdatedAt = m.UpdatedAt,
        LastUsedAt = m.LastUsedAt
    };
}
