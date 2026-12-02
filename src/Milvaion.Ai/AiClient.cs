namespace Milvaion.Ai;

/// <summary>
/// Routes a request to the provider of its connection.
/// </summary>
public class AiClient(IEnumerable<IAiProvider> providers) : IAiClient
{
    private readonly Dictionary<AiProviderType, IAiProvider> _providers = providers.ToDictionary(p => p.Type);

    /// <inheritdoc/>
    public Task<AiCompletion> CompleteAsync(AiProviderConfig connection, AiCompletionRequest request, CancellationToken cancellationToken = default)
        => Resolve(connection).CompleteAsync(Bind(connection, request), cancellationToken);

    /// <inheritdoc/>
    public IAsyncEnumerable<AiStreamEvent> StreamAsync(AiProviderConfig connection, AiCompletionRequest request, CancellationToken cancellationToken = default)
        => Resolve(connection).StreamAsync(Bind(connection, request), cancellationToken);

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
