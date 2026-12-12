using Microsoft.EntityFrameworkCore;
using Milvaion.Domain.Enums;
using Milvasoft.Core.EntityBases.Concrete.Auditing;
using Milvasoft.Milvaion.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Milvaion.Domain;

/// <summary>
/// A set of documents that agents and workflows search by meaning. Its documents are cut into chunks, and every chunk is
/// turned into a vector by the embedding model of an AI connection; a search turns the question into a vector the same
/// way and returns the chunks whose vectors are closest.
/// </summary>
[Table(TableNames.KnowledgeBases)]
[Index(nameof(ProjectId), nameof(Name), IsUnique = true)]
public class KnowledgeBase : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>Id of the owning project.</summary>
    public int ProjectId { get; set; }

    /// <summary>Name, unique in the project. Workflows and agents refer to the base by it.</summary>
    [Required]
    [MaxLength(100)]
    public string Name { get; set; }

    /// <summary>What the base holds.</summary>
    [MaxLength(1000)]
    public string Description { get; set; }

    /// <summary>Name of the AI connection whose embedding model makes the vectors.</summary>
    [Required]
    [MaxLength(100)]
    public string ConnectionName { get; set; }

    /// <summary>The embedding model. Vectors of different models cannot be compared, so it is fixed once the base has documents.</summary>
    [Required]
    [MaxLength(200)]
    public string EmbeddingModel { get; set; }

    /// <summary>Length the vectors are shortened to, for models that can; null for the model's own.</summary>
    public int? Dimensions { get; set; }

    /// <summary>Most characters in a chunk.</summary>
    public int ChunkSize { get; set; } = 1000;

    /// <summary>Characters a chunk repeats from the end of the one before, so that a sentence cut in two is found whole in one of them.</summary>
    public int ChunkOverlap { get; set; } = 150;
}

/// <summary>
/// A document of a <see cref="KnowledgeBase"/>: its text, and where processing it got to.
/// </summary>
[Table(TableNames.KnowledgeDocuments)]
[Index(nameof(KnowledgeBaseId), nameof(Name))]
[Index(nameof(Status))]
public class KnowledgeDocument : AuditableEntity<Guid>, IProjectScoped
{
    /// <summary>Id of the owning project.</summary>
    public int ProjectId { get; set; }

    /// <summary>The base.</summary>
    public Guid KnowledgeBaseId { get; set; }

    /// <summary>Name the document is listed and found by: a file name or a title.</summary>
    [Required]
    [MaxLength(300)]
    public string Name { get; set; }

    /// <summary>Where the text came from.</summary>
    public KnowledgeDocumentSource Source { get; set; }

    /// <summary>The file the text was read from, for a document added from a file.</summary>
    [MaxLength(500)]
    public string FileRef { get; set; }

    /// <summary>The text, until it is cut into chunks; cleared once it is.</summary>
    public string Text { get; set; }

    /// <summary>Where processing got to.</summary>
    public KnowledgeDocumentStatus Status { get; set; }

    /// <summary>Why processing failed.</summary>
    [MaxLength(2000)]
    public string Error { get; set; }

    /// <summary>Number of chunks.</summary>
    public int ChunkCount { get; set; }

    /// <summary>Length of the text.</summary>
    public int CharacterCount { get; set; }

    /// <summary>How many times processing was tried.</summary>
    public int Attempts { get; set; }

    /// <summary>When processing may be tried again after a passing failure, or when a claim on it ends.</summary>
    public DateTime? NextAttemptAt { get; set; }
}

/// <summary>
/// A piece of a <see cref="KnowledgeDocument"/> and its vector.
/// </summary>
[Table(TableNames.KnowledgeChunks)]
[Index(nameof(KnowledgeBaseId))]
[Index(nameof(DocumentId))]
public class KnowledgeChunk : IProjectScoped
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>Id of the owning project.</summary>
    public int ProjectId { get; set; }

    /// <summary>The base.</summary>
    public Guid KnowledgeBaseId { get; set; }

    /// <summary>The document.</summary>
    public Guid DocumentId { get; set; }

    /// <summary>Place of the chunk in the document, from 0.</summary>
    public int Index { get; set; }

    /// <summary>The text.</summary>
    [Required]
    public string Text { get; set; }

    /// <summary>The vector, scaled to length 1.</summary>
    [Required]
    [Column(TypeName = "real[]")]
    public float[] Embedding { get; set; }
}

/// <summary>
/// One message of a conversation an agent remembers: what it was asked, or what it answered.
/// </summary>
[Table(TableNames.AgentMemoryMessages)]
[Index(nameof(ProjectId), nameof(WorkflowId), nameof(ConversationKey), nameof(CreatedAt))]
[Index(nameof(CreatedAt))]
public class AgentMemoryMessage : IProjectScoped
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>Id of the owning project.</summary>
    public int ProjectId { get; set; }

    /// <summary>The workflow of the agent: agents of other workflows do not see the conversation.</summary>
    public Guid WorkflowId { get; set; }

    /// <summary>
    /// The agent step: every agent step of a workflow has a conversation memory of its own. Null on messages stored before
    /// steps were told apart; every agent step of the workflow sees those.
    /// </summary>
    public Guid? WorkflowStepId { get; set; }

    /// <summary>Who the conversation is with: the value of the input field the agent is set to remember by.</summary>
    [Required]
    [MaxLength(200)]
    public string ConversationKey { get; set; }

    /// <summary>True for an answer of the agent, false for what it was asked.</summary>
    public bool FromAgent { get; set; }

    /// <summary>The text.</summary>
    [Required]
    public string Text { get; set; }

    /// <summary>When it was said.</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>When it is forgotten.</summary>
    public DateTime ExpiresAt { get; set; }
}
