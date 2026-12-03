using Milvaion.Ai;
using Milvaion.Application.Interfaces.Secrets;

namespace Milvaion.Application.Features.Ai.Connections;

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
        AllowPrivateNetwork = connection.AllowPrivateAddress
    };

    /// <summary>
    /// Whether the cost of calls through the connection can be computed. False without a connection.
    /// </summary>
    public static bool HasPrices(this AiConnection connection) => connection is { InputPricePerMillion: not null, OutputPricePerMillion: not null };

    /// <summary>
    /// Whether the current project has a secret with that name. A connection without a secret passes.
    /// </summary>
    internal static async Task<bool> HasSecretAsync(this IMilvaionRepositoryBase<ProjectSecret> secretRepository, string secretName, CancellationToken cancellationToken)
        => secretName is null || await secretRepository.GetFirstOrDefaultAsync(s => s.Name == secretName,
                                                                               projection: s => new ProjectSecret { Id = s.Id },
                                                                               cancellationToken: cancellationToken) is not null;
}
