using Microsoft.AspNetCore.Authentication.JwtBearer;
using Milvaion.Api.AppStartup;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace Milvaion.Api.Services;

/// <summary>
/// The bearer options of each OIDC provider. They hold the provider's discovery document and keys, so they are kept
/// until the settings of the provider change.
/// </summary>
public sealed class OidcBearerOptionsCache
{
    private readonly ConcurrentDictionary<string, (string Fingerprint, JwtBearerOptions Options)> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Returns the options of <paramref name="provider"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The settings are invalid, for example plain HTTP when HTTPS is required.</exception>
    public JwtBearerOptions GetFor(ResolvedIdentityProvider provider)
    {
        var fingerprint = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(provider.Oidc)));

        if (_cache.TryGetValue(provider.Name, out var cached) && cached.Fingerprint == fingerprint)
            return cached.Options;

        var options = StartupExtensions.BuildOidcBearerOptions(provider.Oidc);

        _cache[provider.Name] = (fingerprint, options);

        return options;
    }
}
