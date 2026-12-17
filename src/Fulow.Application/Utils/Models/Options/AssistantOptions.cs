namespace Fulow.Application.Utils.Models.Options;

/// <summary>
/// Limits of the assistant.
/// </summary>
public class AssistantOptions
{
    /// <summary>
    /// Configuration section.
    /// </summary>
    public const string SectionKey = "FulowConfig:Assistant";

    /// <summary>
    /// Model calls per message of the user. Confirmations do not start a new count.
    /// </summary>
    public int MaxTurns { get; set; } = 12;

    /// <summary>
    /// Output tokens per model call.
    /// </summary>
    public int MaxOutputTokens { get; set; } = 8192;

    /// <summary>
    /// Tokens, in and out, a conversation may use altogether: a safety limit on what one conversation can spend. Input read
    /// from the prompt cache counts a tenth, as it costs about that.
    /// </summary>
    public long MaxConversationTokens { get; set; } = 2_000_000;

    /// <summary>
    /// Size, in tokens, past which the older turns of a conversation are summarized before the next model call.
    /// </summary>
    public int CompactAtTokens { get; set; } = 100_000;

    /// <summary>
    /// Messages of the user (with everything after each) that stay as they are when a conversation is summarized.
    /// </summary>
    public int KeepTurnsOnCompaction { get; set; } = 4;

    /// <summary>
    /// Whether the model starts with a core set of tools and finds the rest with find_tools. Off: every tool on every call,
    /// which costs more input and suits only models that choose well among many tools.
    /// </summary>
    public bool ToolCatalog { get; set; } = true;

    /// <summary>
    /// Every message first goes through a short model call that writes the request out in full and asks the one question the
    /// assistant cannot do without. Costs one small call per message; off, messages go to the assistant as written.
    /// </summary>
    public bool RefineRequests { get; set; } = true;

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
