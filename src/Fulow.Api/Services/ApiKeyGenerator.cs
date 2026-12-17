using Fulow.Api.Utils;

namespace Fulow.Api.Services;

/// <summary>
/// Issues signed api keys using the configured signing secret.
/// </summary>
/// <param name="fulowConfig"></param>
public class ApiKeyGenerator(FulowConfig fulowConfig) : IApiKeyGenerator
{
    private readonly FulowConfig _fulowConfig = fulowConfig;

    /// <inheritdoc/>
    public int CurrentKeyVersion => _fulowConfig.ApiKey.Version;

    /// <inheritdoc/>
    public string Generate(int apiKeyId, DateTime? expiresAt) => KeyHelper.GenerateApiKey(_fulowConfig.ApiKey.SecretBytes, apiKeyId, _fulowConfig.ApiKey.Version, expiresAt);

    /// <inheritdoc/>
    public string Mask(string key) => KeyHelper.Mask(key);
}
