using Microsoft.EntityFrameworkCore;
using Milvasoft.Core.EntityBases.Concrete;
using Milvasoft.Fulow.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Fulow.Domain;

/// <summary>
/// Something the assistant remembers between conversations: a fact, a decision or a preference. A personal one belongs to
/// one user; one without a user is for everybody in the project.
/// </summary>
[Table(TableNames.AiMemories)]
[Index(nameof(ProjectId), nameof(UserId), nameof(UpdatedAt))]
public class AiMemory : BaseEntity<Guid>, IProjectScoped
{
    /// <summary>Longest text of a memory.</summary>
    public const int MaxTextLength = 1000;

    /// <summary>Id of the project.</summary>
    public int ProjectId { get; set; }

    /// <summary>The user it belongs to. Null: everybody in the project.</summary>
    public int? UserId { get; set; }

    /// <summary>A few words it is about, such as a job name or "deployments".</summary>
    [MaxLength(100)]
    public string Topic { get; set; }

    /// <summary>What is remembered.</summary>
    [MaxLength(MaxTextLength)]
    public string Text { get; set; }

    /// <summary>Who saved it: a user name, or "assistant" with the user it was saved for.</summary>
    [MaxLength(200)]
    public string SavedBy { get; set; }

    /// <summary>The conversation it was saved in, if any.</summary>
    public Guid? ConversationId { get; set; }

    /// <summary>When it was saved (UTC).</summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>When it was last changed (UTC).</summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>When a search last found it (UTC). Memories used recently come first in the prompt.</summary>
    public DateTime? LastUsedAt { get; set; }
}
