namespace Fulow.Ai;

/// <summary>
/// Routes a request to the provider of its connection.
/// </summary>
public class AiClient(IEnumerable<IAiProvider> providers) : IAiClient
{
    private readonly Dictionary<AiProviderType, IAiProvider> _providers = providers.ToDictionary(p => p.Type);

    /// <inheritdoc/>
    public Task<AiCompletion> CompleteAsync(AiProviderConfig connection, AiCompletionRequest request, CancellationToken cancellationToken = default)
        => UsesJsonTools(connection, request)
            ? CompleteWithJsonToolsAsync(connection, request, cancellationToken)
            : Resolve(connection).CompleteAsync(Bind(connection, request), cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<AiStreamEvent> StreamAsync(AiProviderConfig connection, AiCompletionRequest request, CancellationToken cancellationToken = default)
        => UsesJsonTools(connection, request)
            ? StreamWithJsonToolsAsync(connection, request, cancellationToken)
            : Resolve(connection).StreamAsync(Bind(connection, request), cancellationToken);

    private static bool UsesJsonTools(AiProviderConfig connection, AiCompletionRequest request)
        => connection.ToolCalling == AiToolCalling.Json && request.Tools is { Count: > 0 };

    private async Task<AiCompletion> CompleteWithJsonToolsAsync(AiProviderConfig connection, AiCompletionRequest request, CancellationToken cancellationToken)
        => JsonToolCalls.Read(await Resolve(connection).CompleteAsync(Bind(connection, JsonToolCalls.Rewrite(request)), cancellationToken), request.Tools);

    // The JSON is read whole, so the answer arrives in one piece.
    private async IAsyncEnumerable<AiStreamEvent> StreamWithJsonToolsAsync(AiProviderConfig connection, AiCompletionRequest request, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var completion = await CompleteWithJsonToolsAsync(connection, request, cancellationToken);

        if (!string.IsNullOrEmpty(completion.Text))
            yield return new AiStreamEvent { Text = completion.Text };

        yield return new AiStreamEvent { Completion = completion };
    }

    /// <inheritdoc/>
    public Task<AiEmbeddingResult> EmbedAsync(AiProviderConfig connection, AiEmbeddingRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Model))
            throw new AiProviderException("No embedding model given.", false);

        var bound = request with { Config = connection, ApiKey = string.IsNullOrWhiteSpace(request.ApiKey) ? connection.ApiKey : request.ApiKey };

        return Resolve(connection).EmbedAsync(bound, cancellationToken);
    }

    private IAiProvider Resolve(AiProviderConfig connection)
    {
        // An OpenAI-compatible API is served by the OpenAI provider with another endpoint.
        var type = connection.Type == AiProviderType.OpenAICompatible ? AiProviderType.OpenAI : connection.Type;

        return _providers.TryGetValue(type, out var provider)
            ? provider
            : throw new AiProviderException($"Provider type '{connection.Type}' is not supported", false);
    }

    private static AiCompletionRequest Bind(AiProviderConfig connection, AiCompletionRequest request) => request with
    {
        Config = connection,
        ApiKey = string.IsNullOrWhiteSpace(request.ApiKey) ? connection.ApiKey : request.ApiKey,
        Model = string.IsNullOrWhiteSpace(request.Model) ? connection.DefaultModel : request.Model
    };
}
