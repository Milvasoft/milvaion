using Microsoft.EntityFrameworkCore;
using Fulow.Domain.Enums;
using Milvasoft.Core.EntityBases.Concrete;
using Milvasoft.Fulow.Sdk.Domain;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace Fulow.Domain;

/// <summary>
/// A conversation of one user with the assistant, in one project. Nobody else can read or continue it.
/// </summary>
[Table(TableNames.AiConversations)]
[Index(nameof(UserId), nameof(ProjectId), nameof(UpdatedAt))]
public class AiConversation : BaseEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the project the tools work in.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// The user it belongs to.
    /// </summary>
    public int UserId { get; set; }

    /// <summary>
    /// First words of the first message.
    /// </summary>
    [MaxLength(200)]
    public string Title { get; set; }

    /// <summary>
    /// When it started (UTC).
    /// </summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// When something was last said (UTC).
    /// </summary>
    public DateTime UpdatedAt { get; set; }

    /// <summary>
    /// Tokens used so far, estimated where the provider reported none.
    /// </summary>
    public long UsedTokens { get; set; }

    /// <summary>
    /// Until when a request is working on it (UTC, by the database's clock), so that two cannot at once. The request moves it
    /// forward while it works; one whose server died does not.
    /// </summary>
    public DateTime? BusyUntil { get; set; }

    /// <summary>
    /// The request that is working on it.
    /// </summary>
    public Guid? BusyBy { get; set; }

    /// <summary>
    /// Fingerprint of the instructions, connection and model of the last model call. While it stays the same, reasoning the
    /// provider signed in earlier turns is sent back with them, which keeps the whole conversation in the prompt cache.
    /// </summary>
    [MaxLength(64)]
    public string PromptHash { get; set; }

    /// <summary>
    /// Tools the model found or called besides the core set, comma separated. They stay available for the rest of the
    /// conversation.
    /// </summary>
    [MaxLength(4000)]
    public string LoadedTools { get; set; }
}

/// <summary>
/// One message of a conversation.
/// </summary>
[Table(TableNames.AiConversationMessages)]
[Index(nameof(ConversationId), nameof(Sequence), IsUnique = true)]
public class AiConversationMessage : BaseEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the project of the conversation.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// The conversation.
    /// </summary>
    public Guid ConversationId { get; set; }

    /// <summary>
    /// Place in the conversation.
    /// </summary>
    public int Sequence { get; set; }

    /// <summary>
    /// Who it is from.
    /// </summary>
    public AiConversationRole Role { get; set; }

    /// <summary>
    /// The text.
    /// </summary>
    public string Text { get; set; }

    /// <summary>
    /// Provider type <see cref="ProviderContent"/> belongs to.
    /// </summary>
    public AiConnectionProvider? ProviderContentType { get; set; }

    /// <summary>
    /// An assistant message as the provider sent it. Sent back to the same provider type only, never to the browser.
    /// </summary>
    public string ProviderContent { get; set; }

    /// <summary>
    /// The page of the interface a message of the user was sent from, as the model is told it.
    /// </summary>
    [MaxLength(300)]
    public string Page { get; set; }

    /// <summary>
    /// For a summary: the last sequence it covers. The model gets the summary instead of the messages up to it.
    /// </summary>
    public int? SummaryUpTo { get; set; }

    /// <summary>
    /// For a user's message: the request as the pre-layer wrote it out. The model gets it after the message; it is kept so
    /// that later calls send the same conversation and its prompt cache holds.
    /// </summary>
    [MaxLength(2000)]
    public string Understood { get; set; }

    /// <summary>
    /// For a user's message sent from an editor: what the editor held and how to propose a change to it, as the model gets
    /// it after the message.
    /// </summary>
    public string Editor { get; set; }

    /// <summary>
    /// When it was said (UTC).
    /// </summary>
    public DateTime CreatedAt { get; set; }
}

/// <summary>
/// A tool call the assistant asked for. A call that is not read-only runs only after the user who owns the conversation
/// confirmed exactly these arguments, once.
/// </summary>
/// <summary>
/// A file the user attached to a message of the assistant: an image, a PDF or a text file. Kept with the conversation so
/// the model gets it again on later turns, and deleted with it.
/// </summary>
[Table(TableNames.AiConversationAttachments)]
[Index(nameof(MessageId), nameof(Position), IsUnique = true)]
[Index(nameof(ConversationId))]
public class AiConversationAttachment : BaseEntity<Guid>, IProjectScoped
{
    /// <summary>The project.</summary>
    public int ProjectId { get; set; }

    /// <summary>The conversation.</summary>
    public Guid ConversationId { get; set; }

    /// <summary>The user message it came with.</summary>
    public Guid MessageId { get; set; }

    /// <summary>Its place among the message's files.</summary>
    public int Position { get; set; }

    /// <summary>The file's name.</summary>
    [Required]
    [MaxLength(260)]
    public string Name { get; set; }

    /// <summary>Its media type, as checked from the content.</summary>
    [Required]
    [MaxLength(100)]
    public string MediaType { get; set; }

    /// <summary>Its size in bytes.</summary>
    public int Size { get; set; }

    /// <summary>The content. A text file is stored with known secret values replaced by their names.</summary>
    [Required]
    public byte[] Data { get; set; }

    /// <summary>When it was attached (UTC).</summary>
    public DateTime CreatedAt { get; set; }
}

[Table(TableNames.AiToolCalls)]
[Index(nameof(MessageId), nameof(Position), IsUnique = true)]
[Index(nameof(ConversationId))]
public class AiToolCall : BaseEntity<Guid>, IProjectScoped
{
    /// <summary>
    /// Id of the project of the conversation.
    /// </summary>
    public int ProjectId { get; set; }

    /// <summary>
    /// The conversation.
    /// </summary>
    public Guid ConversationId { get; set; }

    /// <summary>
    /// The assistant message that asked for the call.
    /// </summary>
    public Guid MessageId { get; set; }

    /// <summary>
    /// The user who may confirm it.
    /// </summary>
    public int UserId { get; set; }

    /// <summary>
    /// Place among the calls of the message.
    /// </summary>
    public int Position { get; set; }

    /// <summary>
    /// Id the provider gave the call.
    /// </summary>
    [MaxLength(200)]
    public string CallId { get; set; }

    /// <summary>
    /// Name of the tool.
    /// </summary>
    [Required]
    [MaxLength(200)]
    public string ToolName { get; set; }

    /// <summary>
    /// The arguments, as they are shown and run.
    /// </summary>
    public string Arguments { get; set; }

    /// <summary>
    /// Hash over the tool, the arguments, the conversation, the user and the project.
    /// </summary>
    [MaxLength(64)]
    public string ArgumentsHash { get; set; }

    /// <summary>
    /// Whether the call needs a confirmation. Decided from the tool alone when the call is stored.
    /// </summary>
    public bool NeedsConfirmation { get; set; }

    /// <summary>
    /// State of the call.
    /// </summary>
    public AiToolCallStatus Status { get; set; }

    /// <summary>
    /// When it was asked for (UTC).
    /// </summary>
    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// Until when it can be confirmed (UTC).
    /// </summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>
    /// When the user decided (UTC).
    /// </summary>
    public DateTime? DecidedAt { get; set; }

    /// <summary>
    /// What the call would change, as it was shown. A JSON array, or null.
    /// </summary>
    public string Changes { get; set; }

    /// <summary>
    /// What the tool answered.
    /// </summary>
    public string Result { get; set; }
}
