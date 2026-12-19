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

    /// <summary>The assistant is working on it now, also when nobody watches.</summary>
    public bool Busy { get; set; }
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

    /// <summary>The files the user attached to it.</summary>
    public List<AssistantAttachmentDto> Attachments { get; set; } = [];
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

    /// <summary>
    /// The editor the user attached to the conversation, when they asked from a workflow, form or app editor. Its content
    /// comes when it changed since the last message; its kind comes with every message while it is attached.
    /// </summary>
    public AssistantEditorRequest Editor { get; set; }

    /// <summary>Images, PDFs and text files the user attached, at most <see cref="AssistantAttachments.MaxCount"/>.</summary>
    public List<AssistantAttachmentRequest> Attachments { get; set; } = [];

    /// <summary>What the message is about, when it was asked from a page's AI button. The server collects its data.</summary>
    public AssistantSubjectRequest Subject { get; set; }

    /// <summary>Which changes wait for the user: <c>ask</c> (all, the default), <c>auto</c> (only deleting) or <c>all</c> (none).</summary>
    public string Approval { get; set; }
}

/// <summary>
/// A report, logs or a failed execution a message is about. Its data is read and masked by the server, kept with the
/// message and shown as a card.
/// </summary>
public record AssistantSubjectRequest
{
    /// <summary><c>report</c>, <c>logs</c> (of the last 24 hours) or <c>execution</c> (one that failed).</summary>
    public string Kind { get; set; }

    /// <summary>Title of its card.</summary>
    public string Title { get; set; }

    /// <summary>The report or the execution.</summary>
    public Guid? Id { get; set; }

    /// <summary>Only logs of this job.</summary>
    public Guid? JobId { get; set; }

    /// <summary>Only logs of this level.</summary>
    public string Level { get; set; }

    /// <summary>Only logs with this text.</summary>
    public string SearchTerm { get; set; }
}

/// <summary>
/// A file attached to a message.
/// </summary>
public record AssistantAttachmentRequest
{
    /// <summary>The file's name.</summary>
    public string Name { get; set; }

    /// <summary>The media type the browser gave it; checked against the content.</summary>
    public string MediaType { get; set; }

    /// <summary>The content, base64.</summary>
    public string Data { get; set; }
}

/// <summary>
/// A file attached to a message, without its content.
/// </summary>
public class AssistantAttachmentDto
{
    /// <summary>Id, to read the content.</summary>
    public Guid Id { get; set; }

    /// <summary>The file's name.</summary>
    public string Name { get; set; }

    /// <summary>Its media type.</summary>
    public string MediaType { get; set; }

    /// <summary>Its size in bytes.</summary>
    public int Size { get; set; }
}

/// <summary>
/// An editor attached to the assistant: the draft the assistant proposes is shown in it, not saved.
/// </summary>
public record AssistantEditorRequest
{
    /// <summary>workflow, fix, form or app.</summary>
    public string Kind { get; set; }

    /// <summary>What the editor holds now (YAML for a workflow, JSON for a form or an app page); null when unchanged.</summary>
    public string Content { get; set; }

    /// <summary>For fix: the run of the failed step.</summary>
    public Guid? OccurrenceId { get; set; }

    /// <summary>For fix: the key of the failed step.</summary>
    public string StepKey { get; set; }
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

    /// <summary>The kind of the editor attached to the conversation, if any (see <see cref="AssistantEditorRequest.Kind"/>).</summary>
    public string EditorKind { get; set; }

    /// <summary>Which changes wait for the user from here on (see <see cref="AssistantMessageRequest.Approval"/>).</summary>
    public string Approval { get; set; }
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
