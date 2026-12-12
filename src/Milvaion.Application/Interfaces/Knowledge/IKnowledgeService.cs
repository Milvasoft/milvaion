using Milvaion.Application.Interfaces.Ai;
using Milvaion.Application.Workflows;

namespace Milvaion.Application.Interfaces.Knowledge;

/// <summary>
/// Knowledge bases: adding documents, turning them into searchable chunks and searching them by meaning.
/// </summary>
public interface IKnowledgeService
{
    /// <summary>
    /// The base of a project with the name, case ignored, or with the id when the text is one. Null when there is none.
    /// </summary>
    Task<KnowledgeBase> FindBaseAsync(int projectId, string nameOrId, CancellationToken cancellationToken);

    /// <summary>
    /// Stores a document to be processed in the background.
    /// </summary>
    /// <param name="replace">Removes the other documents of the base with the same name.</param>
    Task<KnowledgeDocument> AddDocumentAsync(KnowledgeBase knowledgeBase, string name, string text, string fileRef, KnowledgeDocumentSource source, bool replace, CancellationToken cancellationToken);

    /// <summary>
    /// Cuts a document into chunks and embeds them. Returns null on success, otherwise why it failed and whether trying
    /// again later may help.
    /// </summary>
    Task<(string Error, bool Transient)> ProcessDocumentAsync(Guid documentId, AiCallContext context, CancellationToken cancellationToken);

    /// <summary>
    /// The chunks of the base closest in meaning to the query, best first.
    /// </summary>
    Task<List<KnowledgeSearchHit>> SearchAsync(KnowledgeBase knowledgeBase, string query, int topK, double minScore, AiCallContext context, CancellationToken cancellationToken);

    /// <summary>
    /// Removes the documents of the base with the name, case ignored. Returns how many there were.
    /// </summary>
    Task<int> DeleteDocumentsAsync(KnowledgeBase knowledgeBase, string name, CancellationToken cancellationToken);

    /// <summary>
    /// The number of documents and chunks of the bases.
    /// </summary>
    Task<Dictionary<Guid, (int Documents, int Chunks)>> CountAsync(IReadOnlyList<Guid> knowledgeBaseIds, CancellationToken cancellationToken);

    /// <summary>
    /// Runs the request of a knowledge node.
    /// </summary>
    Task<KnowledgeNodeResult> ExecuteNodeAsync(int projectId, WorkflowKnowledgeRequest request, AiCallContext context, CancellationToken cancellationToken);
}

/// <summary>
/// A chunk a search found.
/// </summary>
public record KnowledgeSearchHit
{
    /// <summary>The document.</summary>
    public Guid DocumentId { get; init; }

    /// <summary>Name of the document.</summary>
    public string DocumentName { get; init; }

    /// <summary>Place of the chunk in the document.</summary>
    public int ChunkIndex { get; init; }

    /// <summary>The text of the chunk.</summary>
    public string Text { get; init; }

    /// <summary>Cosine similarity to the query, -1 to 1; above about 0.5 is usually on topic.</summary>
    public double Score { get; init; }
}

/// <summary>
/// What a knowledge node did: its result, or why it failed.
/// </summary>
/// <param name="Result">The result as JSON, when it succeeded.</param>
/// <param name="Error">Why it failed.</param>
/// <param name="Transient">Whether trying again later may help.</param>
public record KnowledgeNodeResult(string Result, string Error = null, bool Transient = false);
