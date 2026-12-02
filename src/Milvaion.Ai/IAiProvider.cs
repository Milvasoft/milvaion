
namespace Milvaion.Ai;

/// <summary>
/// Sends one prompt to an AI provider.
/// </summary>
public interface IAiProvider
{
    /// <summary>
    /// The API this provider talks to.
    /// </summary>
    AiProviderType Type { get; }

    /// <summary>
    /// Sends the request and returns the answer. Throws <see cref="AiProviderException"/> for API errors.
    /// </summary>
    Task<AiCompletion> CompleteAsync(AiCompletionRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Sends the request and returns the answer as it is generated; the last event holds the completion. Throws
    /// <see cref="AiProviderException"/> for API errors.
    /// </summary>
    IAsyncEnumerable<AiStreamEvent> StreamAsync(AiCompletionRequest request, CancellationToken cancellationToken);
}

/// <summary>
/// A provider-independent prompt.
/// </summary>
public record AiCompletionRequest
{
    /// <summary>The connection. Set by <see cref="IAiClient"/>.</summary>
    public AiProviderConfig Config { get; init; }

    /// <summary>Overrides the connection's key when set.</summary>
    public string ApiKey { get; init; }

    /// <summary>Overrides the connection's default model when set.</summary>
    public string Model { get; init; }
    public string SystemPrompt { get; init; }
    public string Prompt { get; init; }
    public int MaxTokens { get; init; }
    public double? Temperature { get; init; }
    public string Effort { get; init; }
    public bool JsonOutput { get; init; }
}

/// <summary>
/// A provider-independent answer.
/// </summary>
public record AiCompletion
{
    public string Text { get; init; }
    public string Model { get; init; }

    /// <summary>
    /// Why generation stopped, normalized: "end", "max_tokens", "refusal" or the provider's own value.
    /// </summary>
    public string StopReason { get; init; }

    public long? InputTokens { get; init; }
    public long? OutputTokens { get; init; }
}

/// <summary>
/// An error returned by an AI provider. <see cref="IsTransient"/> tells the job whether a retry can help.
/// </summary>
public class AiProviderException(string message, bool isTransient, Exception innerException = null) : Exception(message, innerException)
{
    public bool IsTransient { get; } = isTransient;
}
