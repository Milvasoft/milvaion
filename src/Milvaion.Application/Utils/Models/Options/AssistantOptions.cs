namespace Milvaion.Application.Utils.Models.Options;

/// <summary>
/// Limits of the assistant.
/// </summary>
public class AssistantOptions
{
    /// <summary>
    /// Configuration section.
    /// </summary>
    public const string SectionKey = "MilvaionConfig:Assistant";

    /// <summary>
    /// Model calls per message of the user. Confirmations do not start a new count.
    /// </summary>
    public int MaxTurns { get; set; } = 12;

    /// <summary>
    /// Output tokens per model call.
    /// </summary>
    public int MaxOutputTokens { get; set; } = 8192;

    /// <summary>
    /// Tokens, in and out, a conversation may use altogether.
    /// </summary>
    public long MaxConversationTokens { get; set; } = 400_000;

    /// <summary>
    /// Length of a message of the user.
    /// </summary>
    public int MaxMessageLength { get; set; } = 8_000;

    /// <summary>
    /// Length of a tool result that is given to the model. The rest is cut off.
    /// </summary>
    public int MaxToolResultLength { get; set; } = 20_000;

    /// <summary>
    /// Tool calls per model call.
    /// </summary>
    public int MaxToolCallsPerTurn { get; set; } = 10;

    /// <summary>
    /// Minutes a confirmation can be given.
    /// </summary>
    public int ConfirmationMinutes { get; set; } = 15;

    /// <summary>
    /// Timeout of a model call.
    /// </summary>
    public int ModelTimeoutSeconds { get; set; } = 300;

    /// <summary>
    /// Timeout of a tool call.
    /// </summary>
    public int ToolTimeoutSeconds { get; set; } = 60;
}
