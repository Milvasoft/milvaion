using Milvaion.Domain;
using Milvaion.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Milvaion.Ai;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Interfaces.Files;
using Milvaion.Application.Interfaces.Knowledge;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Knowledge;
using Milvaion.Application.Workflows;
using Milvaion.Infrastructure.Persistence.Context;
using Milvasoft.Milvaion.Sdk.Utils;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Knowledge;

/// <inheritdoc cref="IKnowledgeService"/>
/// <remarks>
/// Vectors are kept in a plain Postgres column (real[]) scaled to length 1, and a search compares the query with every
/// chunk of the base in the API. That needs no database extension and is fast enough for tens of thousands of chunks a
/// base.
/// </remarks>
public class KnowledgeService(MilvaionDbContext dbContext, IAiConnectionClient aiClient, IServiceScopeFactory scopeFactory) : IKnowledgeService
{
    /// <summary>Texts sent to the embedding model in one call.</summary>
    public const int EmbeddingBatchSize = 64;

    /// <summary>Most chunks a document may have.</summary>
    public const int MaxChunksPerDocument = 5000;

    private const int _maxFileBytes = WorkflowFileNodes.MaxReadBytes;

    /// <inheritdoc/>
    public async Task<KnowledgeBase> FindBaseAsync(int projectId, string nameOrId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(nameOrId))
            return null;

        var bases = dbContext.KnowledgeBases.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking().Where(b => b.ProjectId == projectId);

        if (Guid.TryParse(nameOrId, out var id))
            return await bases.FirstOrDefaultAsync(b => b.Id == id, cancellationToken);

        var name = nameOrId.Trim().ToLower();

        return await bases.FirstOrDefaultAsync(b => b.Name.ToLower() == name, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<KnowledgeDocument> AddDocumentAsync(KnowledgeBase knowledgeBase, string name, string text, string fileRef, KnowledgeDocumentSource source, bool replace, CancellationToken cancellationToken)
    {
        if (replace)
            await DeleteDocumentsAsync(knowledgeBase, name, cancellationToken);

        var now = DateTime.UtcNow;

        var document = new KnowledgeDocument
        {
            Id = Guid.CreateVersion7(),
            ProjectId = knowledgeBase.ProjectId,
            KnowledgeBaseId = knowledgeBase.Id,
            Name = Limit(name.Trim(), 300),
            Source = source,
            FileRef = string.IsNullOrWhiteSpace(fileRef) ? null : fileRef.Trim(),
            Text = string.IsNullOrWhiteSpace(fileRef) ? text : null,
            CharacterCount = text?.Length ?? 0,
            Status = KnowledgeDocumentStatus.Pending,
            CreationDate = now,
        };

        dbContext.KnowledgeDocuments.Add(document);
        await dbContext.SaveChangesAsync(cancellationToken);
        dbContext.Entry(document).State = EntityState.Detached;

        return document;
    }

    /// <inheritdoc/>
    public async Task<(string Error, bool Transient)> ProcessDocumentAsync(Guid documentId, AiCallContext context, CancellationToken cancellationToken)
    {
        var documents = dbContext.KnowledgeDocuments.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]);
        var document = await documents.AsNoTracking().FirstOrDefaultAsync(d => d.Id == documentId, cancellationToken);

        if (document == null)
            return ("The document was removed.", false);

        var knowledgeBase = await FindBaseAsync(document.ProjectId, document.KnowledgeBaseId.ToString(), cancellationToken);

        if (knowledgeBase == null)
            return ("The knowledge base was removed.", false);

        string text;

        try
        {
            text = document.FileRef != null ? await ReadFileAsync(document.ProjectId, document.FileRef, cancellationToken) : document.Text;
        }
        catch (FormatException ex)
        {
            return (ex.Message, false);
        }

        var chunks = KnowledgeChunker.Split(text, knowledgeBase.ChunkSize, knowledgeBase.ChunkOverlap);

        if (chunks.Count == 0)
            return ("The document has no text.", false);

        if (chunks.Count > MaxChunksPerDocument)
            return ($"The document makes {chunks.Count} chunks; a document may have at most {MaxChunksPerDocument}. Split it, or make the chunks larger.", false);

        List<float[]> vectors;

        try
        {
            vectors = await EmbedAsync(knowledgeBase, chunks, context with { Operation = "embed-document" }, cancellationToken);
        }
        catch (AiProviderException ex)
        {
            return (ex.Message, ex.IsTransient);
        }
        catch (SecretResolutionException ex)
        {
            return (ex.Message, false);
        }
        catch (KnowledgeException ex)
        {
            return (ex.Message, false);
        }

        var removed = false;

        // The retrying execution strategy needs the whole transaction as one unit it can run again.
        await dbContext.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            dbContext.ChangeTracker.Clear();

            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

            // The document may have been removed while it was embedded.
            if (!await documents.AnyAsync(d => d.Id == documentId, cancellationToken))
            {
                removed = true;
                return;
            }

            await dbContext.KnowledgeChunks.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).Where(c => c.DocumentId == documentId).ExecuteDeleteAsync(cancellationToken);

            for (var i = 0; i < chunks.Count; i++)
            {
                dbContext.KnowledgeChunks.Add(new KnowledgeChunk
                {
                    Id = Guid.CreateVersion7(),
                    ProjectId = document.ProjectId,
                    KnowledgeBaseId = document.KnowledgeBaseId,
                    DocumentId = documentId,
                    Index = i,
                    Text = chunks[i],
                    Embedding = vectors[i],
                });
            }

            await dbContext.SaveChangesAsync(cancellationToken);
            dbContext.ChangeTracker.Clear();

            var now = DateTime.UtcNow;

            await documents.Where(d => d.Id == documentId)
                           .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, KnowledgeDocumentStatus.Ready)
                                                     .SetProperty(d => d.ChunkCount, chunks.Count)
                                                     .SetProperty(d => d.CharacterCount, text.Length)
                                                     .SetProperty(d => d.Text, (string)null)
                                                     .SetProperty(d => d.Error, (string)null)
                                                     .SetProperty(d => d.NextAttemptAt, (DateTime?)null)
                                                     .SetProperty(d => d.LastModificationDate, now), cancellationToken);

            await transaction.CommitAsync(cancellationToken);
        });

        if (removed)
            return ("The document was removed.", false);

        return (null, false);
    }

    /// <inheritdoc/>
    public async Task<List<KnowledgeSearchHit>> SearchAsync(KnowledgeBase knowledgeBase, string query, int topK, double minScore, AiCallContext context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(query))
            return [];

        topK = Math.Clamp(topK, 1, WorkflowKnowledgeNodes.MaxTopK);

        var vector = (await EmbedAsync(knowledgeBase, [query.Length > 8000 ? query[..8000] : query], context with { Operation = "search" }, cancellationToken))[0];

        // The best topK so far, the worst first.
        var best = new PriorityQueue<Guid, float>(topK + 1);

        var candidates = dbContext.KnowledgeChunks.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                  .Where(c => c.KnowledgeBaseId == knowledgeBase.Id && c.ProjectId == knowledgeBase.ProjectId)
                                  .Select(c => new { c.Id, c.Embedding })
                                  .AsAsyncEnumerable();

        await foreach (var candidate in candidates.WithCancellation(cancellationToken))
        {
            var score = AiVectors.Similarity(vector, candidate.Embedding);

            if (score < minScore)
                continue;

            best.Enqueue(candidate.Id, score);

            if (best.Count > topK)
                best.Dequeue();
        }

        var scores = new Dictionary<Guid, float>();

        while (best.TryDequeue(out var id, out var score))
            scores[id] = score;

        if (scores.Count == 0)
            return [];

        var ids = scores.Keys.ToList();

        var hits = await (from c in dbContext.KnowledgeChunks.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                          join d in dbContext.KnowledgeDocuments.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]) on c.DocumentId equals d.Id
                          where ids.Contains(c.Id)
                          select new { c.Id, c.DocumentId, DocumentName = d.Name, c.Index, c.Text }).ToListAsync(cancellationToken);

        return [.. hits.Select(h => new KnowledgeSearchHit
                       {
                           DocumentId = h.DocumentId,
                           DocumentName = h.DocumentName,
                           ChunkIndex = h.Index,
                           Text = h.Text,
                           Score = Math.Round(scores[h.Id], 4),
                       })
                       .OrderByDescending(h => h.Score)];
    }

    /// <inheritdoc/>
    public async Task<int> DeleteDocumentsAsync(KnowledgeBase knowledgeBase, string name, CancellationToken cancellationToken)
    {
        var lowered = name?.Trim().ToLower() ?? string.Empty;

        // Chunks go with their documents (cascade).
        return await dbContext.KnowledgeDocuments.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                              .Where(d => d.KnowledgeBaseId == knowledgeBase.Id && d.ProjectId == knowledgeBase.ProjectId && d.Name.ToLower() == lowered)
                              .ExecuteDeleteAsync(cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<Dictionary<Guid, (int Documents, int Chunks)>> CountAsync(IReadOnlyList<Guid> knowledgeBaseIds, CancellationToken cancellationToken)
    {
        var ids = knowledgeBaseIds.ToList();

        var counts = await dbContext.KnowledgeDocuments.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                    .Where(d => ids.Contains(d.KnowledgeBaseId))
                                    .GroupBy(d => d.KnowledgeBaseId)
                                    .Select(g => new { Id = g.Key, Documents = g.Count(), Chunks = g.Sum(d => d.ChunkCount) })
                                    .ToListAsync(cancellationToken);

        return counts.ToDictionary(c => c.Id, c => (c.Documents, c.Chunks));
    }

    /// <inheritdoc/>
    public async Task<KnowledgeNodeResult> ExecuteNodeAsync(int projectId, WorkflowKnowledgeRequest request, AiCallContext context, CancellationToken cancellationToken)
    {
        if (request == null)
            return new KnowledgeNodeResult(null, "The knowledge node could not read its request.");

        var knowledgeBase = await FindBaseAsync(projectId, request.KnowledgeBase, cancellationToken);

        if (knowledgeBase == null)
            return new KnowledgeNodeResult(null, $"Knowledge base '{request.KnowledgeBase}' was not found in this project.");

        try
        {
            switch (request.Operation)
            {
                case "search":
                    var hits = await SearchAsync(knowledgeBase, request.Query, request.TopK, request.MinScore, context, cancellationToken);

                    var result = new JsonObject
                    {
                        ["query"] = request.Query,
                        ["results"] = new JsonArray([.. hits.Select(h => (JsonNode)new JsonObject
                        {
                            ["documentName"] = h.DocumentName,
                            ["chunkIndex"] = h.ChunkIndex,
                            ["text"] = h.Text,
                            ["score"] = h.Score,
                        })]),
                        ["context"] = WorkflowKnowledgeNodes.Context(hits.Select(h => (h.DocumentName, h.Text))),
                    };

                    return new KnowledgeNodeResult(result.ToJsonString());

                case "delete":
                    if (string.IsNullOrWhiteSpace(request.DocumentName))
                        return new KnowledgeNodeResult(null, "Config.documentName: The name of the document to remove is empty.");

                    var deleted = await DeleteDocumentsAsync(knowledgeBase, request.DocumentName, cancellationToken);

                    return new KnowledgeNodeResult(new JsonObject { ["deleted"] = deleted }.ToJsonString());

                case "add":
                    return await AddFromWorkflowAsync(knowledgeBase, request, context, cancellationToken);

                default:
                    return new KnowledgeNodeResult(null, $"Unknown operation '{request.Operation}'.");
            }
        }
        catch (AiProviderException ex)
        {
            return new KnowledgeNodeResult(null, ex.Message, ex.IsTransient);
        }
        catch (Exception ex) when (ex is SecretResolutionException or KnowledgeException or FormatException)
        {
            return new KnowledgeNodeResult(null, ex.Message);
        }
    }

    /// <summary>
    /// Adds a document and makes it searchable before the node ends, so the next step finds it. The documents it replaces
    /// are removed only once it is.
    /// </summary>
    private async Task<KnowledgeNodeResult> AddFromWorkflowAsync(KnowledgeBase knowledgeBase, WorkflowKnowledgeRequest request, AiCallContext context, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.DocumentName))
            return new KnowledgeNodeResult(null, "Config.documentName: The name of the document is empty. Check the expression that makes it.");

        var hasFile = !string.IsNullOrWhiteSpace(request.File);

        if (!hasFile && string.IsNullOrWhiteSpace(request.Text))
            return new KnowledgeNodeResult(null, "Config.text: The text to add is empty. Check the expression that makes it.");

        var previous = await dbContext.KnowledgeDocuments.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                      .Where(d => d.KnowledgeBaseId == knowledgeBase.Id && d.Name.ToLower() == request.DocumentName.Trim().ToLower())
                                      .Select(d => d.Id)
                                      .ToListAsync(cancellationToken);

        var document = await AddDocumentAsync(knowledgeBase, request.DocumentName, hasFile ? null : request.Text, hasFile ? request.File : null, KnowledgeDocumentSource.Workflow, false, cancellationToken);

        var documents = dbContext.KnowledgeDocuments.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]);

        // Claimed for this node: the background processing leaves it alone.
        await documents.Where(d => d.Id == document.Id)
                       .ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, KnowledgeDocumentStatus.Processing)
                                                 .SetProperty(d => d.NextAttemptAt, (DateTime?)DateTime.UtcNow.AddHours(1)), cancellationToken);

        var (error, transient) = await ProcessDocumentAsync(document.Id, context, cancellationToken);

        if (error != null)
        {
            // A failed add leaves nothing behind: the node is tried again or fails, and the old documents stay.
            await documents.Where(d => d.Id == document.Id).ExecuteDeleteAsync(CancellationToken.None);

            return new KnowledgeNodeResult(null, error, transient);
        }

        if (request.Replace && previous.Count > 0)
            await documents.Where(d => previous.Contains(d.Id)).ExecuteDeleteAsync(cancellationToken);

        var stored = await documents.AsNoTracking().FirstAsync(d => d.Id == document.Id, cancellationToken);

        return new KnowledgeNodeResult(new JsonObject
        {
            ["documentId"] = stored.Id.ToString(),
            ["documentName"] = stored.Name,
            ["chunks"] = stored.ChunkCount,
            ["characters"] = stored.CharacterCount,
            ["replaced"] = request.Replace ? previous.Count : 0,
        }.ToJsonString());
    }

    /// <summary>
    /// The vectors of the texts, scaled to length 1, from the embedding model of the base.
    /// </summary>
    private async Task<List<float[]>> EmbedAsync(KnowledgeBase knowledgeBase, List<string> texts, AiCallContext context, CancellationToken cancellationToken)
    {
        var name = knowledgeBase.ConnectionName.Trim().ToLower();

        var connection = await dbContext.AiConnections.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsNoTracking()
                                        .FirstOrDefaultAsync(c => c.ProjectId == knowledgeBase.ProjectId && c.Name.ToLower() == name, cancellationToken)
                         ?? throw new KnowledgeException($"The AI connection '{knowledgeBase.ConnectionName}' of knowledge base '{knowledgeBase.Name}' was not found.");

        var vectors = new List<float[]>(texts.Count);

        foreach (var batch in texts.Chunk(EmbeddingBatchSize))
        {
            var result = await aiClient.EmbedAsync(connection, new AiEmbeddingRequest
            {
                Model = knowledgeBase.EmbeddingModel,
                Dimensions = knowledgeBase.Dimensions,
                Inputs = batch,
            }, context, cancellationToken);

            vectors.AddRange(result.Vectors.Select(AiVectors.Normalize));
        }

        // A base holds vectors of one length; another length means the model or its settings changed.
        var length = vectors[0].Length;

        if (vectors.Exists(v => v.Length != length))
            throw new KnowledgeException("The embedding model returned vectors of different lengths.");

        return vectors;
    }

    /// <summary>
    /// The text of a stored file of the project.
    /// </summary>
    private async Task<string> ReadFileAsync(int projectId, string fileRef, CancellationToken cancellationToken)
    {
        if (!MilvaionFileRef.TryParse(fileRef, out var parsed))
            throw new FormatException($"'{fileRef}' is not a valid file ref.");

        // Its own scope: the file service sees only the files of the project it is entered into.
        await using var scope = scopeFactory.CreateAsyncScope();

        var files = scope.ServiceProvider.GetRequiredService<IFileService>();

        if (!files.Enabled)
            throw new FormatException("Files are turned off on this instance (FileStore:Provider is None).");

        using var project = scope.ServiceProvider.GetRequiredService<IProjectContext>().EnterProjectScope(projectId);

        var (file, stream) = await files.OpenAsync(parsed.Id, cancellationToken);

        if (file == null)
            throw new FormatException($"File {parsed.Name} was not found. It may have expired or belong to another project.");

        await using (stream)
        {
            if (file.Size > _maxFileBytes)
                throw new FormatException($"{file.Name} is {file.Size / 1024 / 1024} MB; files up to {_maxFileBytes / 1024 / 1024} MB can be added.");

            using var memory = new MemoryStream();

            await stream.CopyToAsync(memory, cancellationToken);

            return KnowledgeText.Extract(memory.ToArray(), file.Name);
        }
    }

    private static string Limit(string text, int length) => text.Length > length ? text[..length] : text;
}

/// <summary>
/// A knowledge base cannot do what was asked, for a reason that trying again does not change.
/// </summary>
public class KnowledgeException(string message) : Exception(message);
