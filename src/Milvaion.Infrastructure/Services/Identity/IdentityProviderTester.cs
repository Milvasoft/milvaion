using Microsoft.Extensions.Logging;
using Milvaion.Application.Interfaces;
using System.Text.Json;

namespace Milvaion.Infrastructure.Services.Identity;

/// <inheritdoc cref="IIdentityProviderTester"/>
public sealed class IdentityProviderTester(IHttpClientFactory httpClientFactory, ILdapAuthenticator ldapAuthenticator, ILogger<IdentityProviderTester> logger) : IIdentityProviderTester
{
    /// <summary>Name of the HTTP client. It does not follow redirects and limits the size of the answer.</summary>
    public const string HttpClientName = "identity-provider-test";

    /// <summary>Largest answer that is read.</summary>
    public const int MaxResponseBytes = 256 * 1024;

    private static readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

    /// <inheritdoc/>
    public async Task<IdentityProviderTestOutcome> TestAsync(ResolvedIdentityProvider provider, CancellationToken cancellationToken = default)
    {
        if (provider.SettingsUnreadable)
            return IdentityProviderTestOutcome.SettingsUnreadable;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);

        try
        {
            // WaitAsync because a directory connection cannot be cancelled.
            return provider.Type == ExternalProvider.Oidc
                ? await TestOidcAsync(provider.Oidc, timeout.Token)
                : await ldapAuthenticator.TestAsync(provider.Ldap, _timeout, timeout.Token).WaitAsync(timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return IdentityProviderTestOutcome.Unreachable;
        }
    }

    private async Task<IdentityProviderTestOutcome> TestOidcAsync(OidcOptions oidc, CancellationToken cancellationToken)
    {
        var metadataAddress = string.IsNullOrWhiteSpace(oidc.MetadataAddress)
            ? $"{oidc.Authority.TrimEnd('/')}/.well-known/openid-configuration"
            : oidc.MetadataAddress;

        var (reached, metadata) = await GetJsonAsync(metadataAddress, oidc.RequireHttpsMetadata, cancellationToken);

        if (!reached)
            return IdentityProviderTestOutcome.Unreachable;

        using (metadata)
        {
            var issuer = ReadString(metadata, "issuer");
            var keysAddress = ReadString(metadata, "jwks_uri");

            if (issuer is null || keysAddress is null || ReadString(metadata, "authorization_endpoint") is null || ReadString(metadata, "token_endpoint") is null)
                return IdentityProviderTestOutcome.InvalidMetadata;

            if (!oidc.AcceptsIssuer(issuer))
                return IdentityProviderTestOutcome.IssuerMismatch;

            var (_, keys) = await GetJsonAsync(keysAddress, oidc.RequireHttpsMetadata, cancellationToken);

            using (keys)
            {
                var hasKeys = keys?.RootElement.ValueKind == JsonValueKind.Object
                              && keys.RootElement.TryGetProperty("keys", out var list)
                              && list.ValueKind == JsonValueKind.Array
                              && list.GetArrayLength() > 0;

                return hasKeys ? IdentityProviderTestOutcome.Success : IdentityProviderTestOutcome.KeysUnavailable;
            }
        }
    }

    /// <summary>
    /// Reads a JSON document. <c>Reached</c> is false unless the address answered 200; the document is null when the answer
    /// is not JSON.
    /// </summary>
    private async Task<(bool Reached, JsonDocument Document)> GetJsonAsync(string address, bool requireHttps, CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && (requireHttps || uri.Scheme != Uri.UriSchemeHttp)))
            return (false, null);

        try
        {
            using var client = httpClientFactory.CreateClient(HttpClientName);

            // Buffers the whole body, which MaxResponseContentBufferSize limits.
            using var response = await client.GetAsync(uri, cancellationToken);

            if (response.StatusCode != System.Net.HttpStatusCode.OK)
                return (false, null);

            return (true, JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken)));
        }
        catch (HttpRequestException ex)
        {
            logger.LogInformation("Identity provider test could not reach {Host}: {Reason}", uri.Host, ex.HttpRequestError);

            return (false, null);
        }
        catch (JsonException)
        {
            return (true, null);
        }
    }

    private static string ReadString(JsonDocument document, string name)
        => document?.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
