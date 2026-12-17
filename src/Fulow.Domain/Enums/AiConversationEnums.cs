namespace Fulow.Domain.Enums;

/// <summary>
/// Who a stored conversation message is from. The values match <c>Fulow.Ai.AiMessageRole</c>.
/// </summary>
public enum AiConversationRole
{
    /// <summary>The user.</summary>
    User = 0,

    /// <summary>The model.</summary>
    Assistant = 1,

    /// <summary>Results of tool calls.</summary>
    Tool = 2,

    /// <summary>
    /// A summary of the earlier messages, up to <see cref="AiConversationMessage.SummaryUpTo"/>. The model gets it in their
    /// place; the user still sees them.
    /// </summary>
    Summary = 3
}

/// <summary>
/// State of a tool call of the assistant.
/// </summary>
public enum AiToolCallStatus
{
    /// <summary>A read-only call that has not run yet.</summary>
    Queued = 0,

    /// <summary>Waits for the user's confirmation.</summary>
    AwaitingConfirmation = 1,

    /// <summary>Is running, or was running when the server stopped.</summary>
    Running = 2,

    /// <summary>Has run.</summary>
    Done = 3,

    /// <summary>Ran and failed.</summary>
    Failed = 4,

    /// <summary>The user refused it.</summary>
    Rejected = 5,

    /// <summary>Was not confirmed in time, or the conversation went on without it.</summary>
    Dropped = 6
}
