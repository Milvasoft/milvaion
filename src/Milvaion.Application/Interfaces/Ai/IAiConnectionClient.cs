using Milvaion.Ai;
using Milvaion.Application.Interfaces.Secrets;

namespace Milvaion.Application.Interfaces.Ai;

/// <summary>
/// Calls a provider through a stored connection: reads the key, makes the call and records what it used. The API makes every
/// AI call through it.
/// </summary>
public interface IAiConnectionClient
{
    /// <summary>
    /// Makes the call.
    /// </summary>
    /// <exception cref="AiProviderException">The provider rejected the request or could not be reached.</exception>
    /// <exception cref="SecretResolutionException">The key could not be read, the connection is disabled or a budget refuses the call.</exception>
    Task<AiCompletion> CompleteAsync(AiConnection connection, AiCompletionRequest request, AiCallContext context, CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes the call and streams the answer. A call that is broken off is recorded with an unknown cost, since the provider
    /// charges for what it has written by then.
    /// </summary>
    /// <exception cref="AiProviderException">The provider rejected the request or could not be reached.</exception>
    /// <exception cref="SecretResolutionException">The key could not be read, the connection is disabled or a budget refuses the call.</exception>
    IAsyncEnumerable<AiStreamEvent> StreamAsync(AiConnection connection, AiCompletionRequest request, AiCallContext context, CancellationToken cancellationToken = default);

    /// <summary>
    /// Turns texts into vectors with an embedding model of the connection, and records what it used.
    /// </summary>
    /// <exception cref="AiProviderException">The provider rejected the request, could not be reached or has no embeddings.</exception>
    /// <exception cref="SecretResolutionException">The key could not be read, the connection is disabled or a budget refuses the call.</exception>
    Task<AiEmbeddingResult> EmbedAsync(AiConnection connection, AiEmbeddingRequest request, AiCallContext context, CancellationToken cancellationToken = default)
        => throw new AiProviderException("Embeddings are not supported.", false);
}

/// <summary>
/// What a call made by the API belongs to.
/// </summary>
public record AiCallContext
{
    /// <summary>What made the call.</summary>
    public AiUsageSource Source { get; init; } = AiUsageSource.Assistant;

    /// <summary>What the call is for.</summary>
    public string Operation { get; init; }

    /// <summary>User who asked for it.</summary>
    public string UserName { get; init; }

    /// <summary>Execution it belongs to.</summary>
    public Guid? OccurrenceId { get; init; }

    /// <summary>Workflow it belongs to.</summary>
    public Guid? WorkflowId { get; init; }

    /// <summary>Workflow run it belongs to.</summary>
    public Guid? WorkflowRunId { get; init; }

    /// <summary>Workflow step it belongs to.</summary>
    public Guid? WorkflowStepId { get; init; }

    /// <summary>Request timeout.</summary>
    public int TimeoutSeconds { get; init; } = 120;

    /// <summary>Lets a disabled connection be used, so it can be tested before it is enabled.</summary>
    public bool AllowDisabled { get; init; }
}
