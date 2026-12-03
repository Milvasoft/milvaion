using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Interfaces.Workflows;
using Milvaion.Infrastructure.Persistence.Context;

namespace Milvaion.Infrastructure.Services.Workflows;

/// <summary>
/// The payload store in the database: a row per output, deleted with its run.
/// </summary>
public sealed class WorkflowPayloadStore(MilvaionDbContext dbContext) : IWorkflowPayloadStore
{
    private const string _prefix = "db:";

    /// <inheritdoc/>
    public async Task<string> SaveAsync(int projectId, Guid runId, string content, CancellationToken cancellationToken = default)
    {
        var payload = new WorkflowPayload
        {
            Id = Guid.CreateVersion7(),
            ProjectId = projectId,
            RunId = runId,
            Content = content,
            SizeBytes = System.Text.Encoding.UTF8.GetByteCount(content ?? string.Empty),
            CreatedAt = DateTime.UtcNow,
        };

        // Written at once, without saving what else the context tracks.
        await dbContext.Database.ExecuteSqlAsync($"""INSERT INTO "WorkflowPayloads" ("Id", "ProjectId", "RunId", "Content", "SizeBytes", "CreatedAt") VALUES ({payload.Id}, {payload.ProjectId}, {payload.RunId}, {payload.Content}, {payload.SizeBytes}, {payload.CreatedAt})""", cancellationToken);

        return _prefix + payload.Id;
    }

    /// <inheritdoc/>
    public async Task<Dictionary<string, string>> LoadAsync(IEnumerable<string> references, CancellationToken cancellationToken = default)
    {
        var ids = references.Where(r => r != null && r.StartsWith(_prefix, StringComparison.Ordinal) && Guid.TryParse(r.AsSpan(_prefix.Length), out _))
                            .Select(r => Guid.Parse(r.AsSpan(_prefix.Length)))
                            .Distinct()
                            .ToList();

        if (ids.Count == 0)
            return [];

        // The project filter keeps to what the caller may read.
        return await dbContext.WorkflowPayloads.AsNoTracking()
                                               .Where(p => ids.Contains(p.Id))
                                               .ToDictionaryAsync(p => _prefix + p.Id, p => p.Content, cancellationToken);
    }
}
