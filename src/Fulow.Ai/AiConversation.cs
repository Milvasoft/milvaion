namespace Fulow.Ai;

/// <summary>
/// One message of a conversation.
/// </summary>
public record AiMessage
{
    /// <summary>Who the message is from.</summary>
    public AiMessageRole Role { get; init; }

    /// <summary>The text, if any.</summary>
    public string Text { get; init; }

    /// <summary>Images and PDFs the user attached, sent to the model with the text.</summary>
    public IReadOnlyList<AiAttachment> Attachments { get; init; } = [];

    /// <summary>Tool calls the assistant asked for.</summary>
    public IReadOnlyList<AiToolCall> ToolCalls { get; init; } = [];

    /// <summary>Results of the calls of the assistant message before this one, on a <see cref="AiMessageRole.Tool"/> message.</summary>
    public IReadOnlyList<AiToolResult> ToolResults { get; init; } = [];

    /// <summary>
    /// The assistant message as the provider sent it, such as reasoning blocks it wants back unchanged. Sent only to the
    /// provider type it came from.
    /// </summary>
    public AiProviderContent ProviderContent { get; init; }
}

/// <summary>
/// A file attached to a user message: an image (PNG, JPEG, GIF, WebP) or a PDF. Text files are sent as text instead.
/// </summary>
/// <param name="Name">The file's name.</param>
/// <param name="MediaType">Its media type, one of <see cref="ImageTypes"/> or <see cref="Pdf"/>.</param>
/// <param name="Data">Its bytes.</param>
public record AiAttachment(string Name, string MediaType, byte[] Data)
{
    /// <summary>The media type of a PDF.</summary>
    public const string Pdf = "application/pdf";

    /// <summary>The image types every provider reads.</summary>
    public static readonly IReadOnlySet<string> ImageTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "image/png", "image/jpeg", "image/gif", "image/webp" };

    /// <summary>Whether it is an image.</summary>
    public bool IsImage => ImageTypes.Contains(MediaType);

    /// <summary>Whether it is a PDF.</summary>
    public bool IsPdf => string.Equals(MediaType, Pdf, StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Who a message is from.
/// </summary>
public enum AiMessageRole
{
    /// <summary>The user.</summary>
    User,

    /// <summary>The model.</summary>
    Assistant,

    /// <summary>Results of tool calls.</summary>
    Tool
}

/// <summary>
/// An assistant message in the provider's own format.
/// </summary>
/// <param name="Provider">Provider type the content belongs to.</param>
/// <param name="Json">The content, as JSON.</param>
public record AiProviderContent(AiProviderType Provider, string Json);

/// <summary>
/// A tool the model may ask for.
/// </summary>
/// <param name="Name">Name of the tool.</param>
/// <param name="Description">What it does.</param>
/// <param name="InputSchema">JSON Schema of the arguments, an object.</param>
public record AiToolDefinition(string Name, string Description, string InputSchema);

/// <summary>
/// A tool call the model asked for. Nothing has been run.
/// </summary>
/// <param name="Id">Id of the call, repeated in the result.</param>
/// <param name="Name">Name of the tool.</param>
/// <param name="Arguments">The arguments, a JSON object. May be invalid JSON when the answer was cut off.</param>
public record AiToolCall(string Id, string Name, string Arguments);

/// <summary>
/// The result of a tool call.
/// </summary>
/// <param name="CallId">Id of the call.</param>
/// <param name="Name">Name of the tool.</param>
/// <param name="Content">The result as text.</param>
/// <param name="IsError">Whether the call failed or was refused.</param>
public record AiToolResult(string CallId, string Name, string Content, bool IsError);
