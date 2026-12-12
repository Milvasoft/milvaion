namespace Milvaion.Ai;

/// <summary>
/// Calls the AI provider a connection points at. The only entry point the API and the worker use.
/// </summary>
public interface IAiClient
{
    /// <summary>
    /// Sends the request and returns the whole answer.
    /// </summary>
    /// <param name="connection">Provider, endpoint and key to use.</param>
    /// <param name="request">The prompt. Its <see cref="AiCompletionRequest.Model"/> and <see cref="AiCompletionRequest.ApiKey"/> win over the connection's.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="AiProviderException">The provider rejected the request or could not be reached.</exception>
    Task<AiCompletion> CompleteAsync(AiProviderConfig connection, AiCompletionRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends the request and returns the answer as it is generated. The last event carries the
    /// <see cref="AiStreamEvent.Completion"/> with the whole text, the stop reason and the token counts.
    /// </summary>
    /// <param name="connection">Provider, endpoint and key to use.</param>
    /// <param name="request">The prompt.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="AiProviderException">The provider rejected the request or could not be reached. May be thrown after some text has been returned.</exception>
    IAsyncEnumerable<AiStreamEvent> StreamAsync(AiProviderConfig connection, AiCompletionRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Turns texts into vectors with an embedding model.
    /// </summary>
    /// <exception cref="AiProviderException">The provider rejected the request, could not be reached or has no embeddings.</exception>
    Task<AiEmbeddingResult> EmbedAsync(AiProviderConfig connection, AiEmbeddingRequest request, CancellationToken cancellationToken = default)
        => throw new AiProviderException("Embeddings are not supported by this client.", false);
}

/// <summary>
/// One piece of a streamed answer: either a piece of text or, last, the completion.
/// </summary>
public record AiStreamEvent
{
    /// <summary>The next piece of text, or null on the last event.</summary>
    public string Text { get; init; }

    /// <summary>The finished answer, on the last event only.</summary>
    public AiCompletion Completion { get; init; }
}
