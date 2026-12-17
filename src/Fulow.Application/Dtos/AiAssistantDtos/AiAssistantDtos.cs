using Fulow.Application.Dtos.AiFailureAnalysisDtos;

namespace Fulow.Application.Dtos.AiAssistantDtos;

/// <summary>
/// What the panel needs to start.
/// </summary>
public class AssistantSettingsDto
{
    /// <summary>The connections that can be picked.</summary>
    public List<AiConnectionOptionDto> Connections { get; set; }

    /// <summary>Length of a message.</summary>
    public int MaxMessageLength { get; set; }
}

/// <summary>
/// A conversation.
/// </summary>
public class AssistantConversationDto
{
    /// <summary>Id.</summary>
    public Guid Id { get; set; }

    /// <summary>First words of the first message.</summary>
    public string Title { get; set; }

    /// <summary>When something was last said (UTC).</summary>
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// A conversation with its messages.
/// </summary>
public class AssistantConversationDetailDto : AssistantConversationDto
{
    /// <summary>The messages, oldest first.</summary>
    public List<AssistantMessageDto> Messages { get; set; }
}

/// <summary>
/// A message. Show the text as plain text only.
/// </summary>
public class AssistantMessageDto
{
    /// <summary>Who it is from.</summary>
    public AiConversationRole Role { get; set; }

    /// <summary>The text.</summary>
    public string Text { get; set; }

    /// <summary>The tool calls the assistant asked for in it.</summary>
    public List<AssistantToolCallDto> ToolCalls { get; set; } = [];
}

/// <summary>
/// A tool call.
/// </summary>
public class AssistantToolCallDto
{
    /// <summary>Id, to decide on it.</summary>
    public Guid Id { get; set; }

    /// <summary>Name of the tool.</summary>
    public string Tool { get; set; }

    /// <summary>The exact arguments, a JSON object.</summary>
    public string Arguments { get; set; }

    /// <summary>Identifies tool and arguments; sent back with the decision.</summary>
    public string Hash { get; set; }

    /// <summary>State.</summary>
    public AiToolCallStatus Status { get; set; }

    /// <summary>Until when it can be confirmed (UTC).</summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>What the call would change, when it creates or changes a job or a workflow.</summary>
    public List<AssistantChangeDto> Changes { get; set; }
}

/// <summary>
/// One field a call would change.
/// </summary>
public class AssistantChangeDto
{
    /// <summary>The field.</summary>
    public string Field { get; set; }

    /// <summary>What it is now. Null when something is created.</summary>
    public string Before { get; set; }

    /// <summary>What it would be.</summary>
    public string After { get; set; }
}

/// <summary>
/// Something to say.
/// </summary>
public record AssistantMessageRequest
{
    /// <summary>The conversation, or null to start one.</summary>
    public Guid? ConversationId { get; set; }

    /// <summary>The connection to use.</summary>
    public Guid ConnectionId { get; set; }

    /// <summary>The message.</summary>
    public string Text { get; set; }

    /// <summary>
    /// The page of the interface the user is on when sending, as its path (with the ids in it) and title, so
    /// "this job" or "this run" can be understood. Optional; only the message it comes with is about it.
    /// </summary>
    public string Page { get; set; }
}

/// <summary>
/// A decision on one tool call.
/// </summary>
public record AssistantDecisionRequest
{
    /// <summary>The conversation.</summary>
    public Guid ConversationId { get; set; }

    /// <summary>The connection to go on with.</summary>
    public Guid ConnectionId { get; set; }

    /// <summary>The call.</summary>
    public Guid CallId { get; set; }

    /// <summary>Hash of the tool and arguments the user saw.</summary>
    public string Hash { get; set; }

    /// <summary>True to run it, false to refuse it.</summary>
    public bool Approve { get; set; }
}

/// <summary>
/// One event of a streamed answer.
/// </summary>
public class AssistantEventDto
{
    /// <summary><c>conversation</c>, <c>text</c>, <c>tool</c>, <c>confirm</c>, <c>done</c> or <c>error</c>.</summary>
    public string Type { get; set; }

    /// <summary>Id of the conversation, on <c>conversation</c>.</summary>
    public Guid? ConversationId { get; set; }

    /// <summary>Text, on <c>text</c>; the message, on <c>error</c>.</summary>
    public string Text { get; set; }

    /// <summary>The call, on <c>tool</c> and <c>confirm</c>.</summary>
    public AssistantToolCallDto Call { get; set; }

    /// <summary>Why the answer ended, on <c>done</c>: <c>end</c>, <c>confirm</c>, <c>max_tokens</c> or <c>turns</c>.</summary>
    public string Reason { get; set; }

    /// <summary>For a question of the pre-layer: the answers the user can pick.</summary>
    public List<string> Options { get; set; }
}
