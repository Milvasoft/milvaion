using Fulow.Ai;
using Fulow.Application.Interfaces.Secrets;

namespace Fulow.Application.Features.Ai.Connections;

/// <summary>
/// Turns a stored connection into what <see cref="IAiClient"/> takes.
/// </summary>
public static class AiConnectionExtensions
{
    /// <summary>
    /// The reference to the secret that holds the key. Only the project's own secrets are looked at, never
    /// environment variables or a vault, since the connection names a project secret.
    /// </summary>
    public static string KeyReference(this AiConnection connection) => string.IsNullOrWhiteSpace(connection.SecretName) ? null : SecretReferences.Format($"db:{connection.SecretName}");

    /// <summary>
    /// The settings of <paramref name="connection"/> with <paramref name="apiKey"/> as the key.
    /// </summary>
    public static AiProviderConfig ToProviderConfig(this AiConnection connection, string apiKey) => new()
    {
        Type = (AiProviderType)connection.Provider,
        ApiKey = apiKey,
        BaseUrl = connection.BaseUrl,
        DefaultModel = connection.DefaultModel,
        Models = [.. connection.Models ?? []],
        AllowPrivateNetwork = connection.AllowPrivateAddress,
        ToolCalling = connection.Profile().ToolCalling
    };

    /// <summary>What the connection's default model can do: its family's values with the connection's own in their place.</summary>
    public static AiModelProfile Profile(this AiConnection connection, string model = null)
        => ModelProfiles.For(string.IsNullOrWhiteSpace(model) ? connection.DefaultModel : model,
                             connection.ContextWindow,
                             connection.MaxTools,
                             connection.JsonToolCalls is { } json ? (json ? AiToolCalling.Json : AiToolCalling.Native) : null,
                             connection.SmallModel is { } small ? (small ? AiModelTier.Small : AiModelTier.Large) : null);

    /// <summary>
    /// Whether the cost of calls through the connection can be computed. False without a connection.
    /// </summary>
    public static bool HasPrices(this AiConnection connection) => connection is { InputPricePerMillion: not null, OutputPricePerMillion: not null };

    /// <summary>
    /// Whether the current project has a secret with that name. A connection without a secret passes.
    /// </summary>
    internal static async Task<bool> HasSecretAsync(this IFulowRepositoryBase<ProjectSecret> secretRepository, string secretName, CancellationToken cancellationToken)
        => secretName is null || await secretRepository.GetFirstOrDefaultAsync(s => s.Name == secretName,
                                                                               projection: s => new ProjectSecret { Id = s.Id },
                                                                               cancellationToken: cancellationToken) is not null;
}
