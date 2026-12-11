using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Milvaion.Application.Connectors;
using Milvaion.Domain;
using Milvaion.Application.Interfaces;
using Milvaion.Application.Interfaces.Coordination;
using Milvaion.Application.Interfaces.Secrets;
using Milvaion.Application.Utils.Models.Options;
using Milvaion.Infrastructure.Persistence.Context;
using System.Buffers.Text;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Milvaion.Infrastructure.Services.Connectors;

/// <summary>
/// OAuth 2 sign-in of connector connections (authorization code with PKCE), and their access tokens.
/// </summary>
/// <remarks>
/// <para>The state of a sign-in is kept in the key-value store for a few minutes and can be used once. The refresh token
/// is a project secret, encrypted like any other; the connection's secret slot names it. An access token is cached in the
/// key-value store, encrypted, until shortly before it expires.</para>
/// <para>Meta (Facebook, Instagram, WhatsApp) has no refresh tokens. Its long-lived token is stored instead, and exchanged
/// for a new long-lived one when the cached token runs out, which keeps it alive as long as the connection is used.</para>
/// <para>Token requests go through the guarded HTTP client: no private or local address, no redirects. Tokens and codes are
/// never logged.</para>
/// </remarks>
public sealed class ConnectorOAuthService(IServiceScopeFactory scopeFactory,
                                          IKeyValueStore store,
                                          ISecretCipher cipher,
                                          IHttpClientFactory httpClientFactory,
                                          IOptions<ConnectorOAuthOptions> options,
                                          TimeProvider timeProvider,
                                          ILogger<ConnectorOAuthService> logger) : IConnectorOAuthService
{
    /// <summary>
    /// Name of the HTTP client.
    /// </summary>
    public const string ClientName = "Milvaion.ConnectorOAuth";

    /// <summary>
    /// Provider whose long-lived token is exchanged instead of refreshed.
    /// </summary>
    public const string MetaProvider = "meta";

    private const string _statePrefix = "connector-oauth:state:";
    private const string _tokenPrefix = "connector-oauth:token:";
    private const string _lockPrefix = "connector-oauth:lock:";
    private static readonly TimeSpan _lockTime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan _maxCacheTime = TimeSpan.FromHours(12);

    private sealed record SignInState(int ProjectId, Guid ConnectionId, string Auth, string Verifier, string RedirectUri, string ReturnUrl);

    private sealed record TokenAnswer(string AccessToken, string RefreshToken, int? ExpiresIn);

    /// <inheritdoc/>
    public async Task<string> StartAsync(ConnectorConnection connection, ConnectorAuth auth, string callbackBaseUrl, string returnUrl, CancellationToken cancellationToken = default)
    {
        var client = ClientOf(auth);

        if (!cipher.IsConfigured)
            throw new ConnectorException("Database secrets are not enabled, so a sign-in cannot be stored: the server has no encryption key (MilvaionConfig:Secrets:Database:EncryptionKey).");

        if (CheckUrl(client.AuthorizeUrl) is { } problem)
            throw new ConnectorException($"Sign-in address of '{auth.Provider}': {problem}");

        var state = RandomText();
        var verifier = RandomText();
        var redirectUri = callbackBaseUrl.TrimEnd('/') + IConnectorOAuthService.CallbackPath;
        var saved = new SignInState(connection.ProjectId, connection.Id, auth.Key, verifier, redirectUri, returnUrl);

        await store.SetAsync(_statePrefix + state, JsonSerializer.Serialize(saved), TimeSpan.FromMinutes(Math.Clamp(options.Value.StateMinutes, 1, 60)), cancellationToken);

        var query = new List<KeyValuePair<string, string>>
        {
            new("response_type", "code"),
            new("client_id", client.ClientId),
            new("redirect_uri", redirectUri),
            new("state", state),
            new("code_challenge", Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))),
            new("code_challenge_method", "S256"),
        };

        if (auth.Scopes is { Count: > 0 } scopes)
            query.Add(new("scope", string.Join(auth.Provider == MetaProvider ? ',' : ' ', scopes)));

        foreach (var (name, value) in auth.AuthorizeParams ?? [])
        {
            if (!query.Exists(q => q.Key == name))
                query.Add(new(name, value));
        }

        var separator = client.AuthorizeUrl.Contains('?') ? '&' : '?';

        return client.AuthorizeUrl + separator + string.Join('&', query.Select(q => $"{Uri.EscapeDataString(q.Key)}={Uri.EscapeDataString(q.Value ?? string.Empty)}"));
    }

    /// <inheritdoc/>
    public async Task<ConnectorOAuthOutcome> CompleteAsync(string state, string code, string error, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(state) || state.Length > 100)
            return null;

        var key = _statePrefix + state;
        var text = await store.GetAsync(key, cancellationToken);

        // Used once: whoever deletes it finishes the sign-in.
        if (text == null || !await store.DeleteIfEqualsAsync(key, text, cancellationToken))
            return null;

        var saved = JsonSerializer.Deserialize<SignInState>(text);

        try
        {
            if (!string.IsNullOrEmpty(error))
                throw new ConnectorException(error == "access_denied" ? "The sign-in was cancelled." : $"The provider refused the sign-in: {Short(error)}");

            if (string.IsNullOrWhiteSpace(code))
                throw new ConnectorException("The provider sent no code.");

            await using var scope = scopeFactory.CreateAsyncScope();
            var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

            var connection = await dbContext.ConnectorConnections.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                                                 .AsTracking().FirstOrDefaultAsync(c => c.Id == saved.ConnectionId && c.ProjectId == saved.ProjectId, cancellationToken)
                             ?? throw new ConnectorException("The connection was deleted.");

            var connector = await ConnectorJobExpander.FindAsync(dbContext, connection.ProjectId, connection.ConnectorKey, null, cancellationToken);
            var auth = connector?.Auth.Find(a => a.Key == saved.Auth && a.Type == ConnectorAuthType.OAuth2)
                       ?? throw new ConnectorException("The connector has no such sign-in any more.");

            var client = ClientOf(auth);
            var answer = await RequestTokenAsync(auth, client, cancellationToken,
                                                 ("grant_type", "authorization_code"),
                                                 ("code", code),
                                                 ("redirect_uri", saved.RedirectUri),
                                                 ("code_verifier", saved.Verifier));

            if (auth.Provider == MetaProvider)
                answer = await ExchangeMetaAsync(auth, client, answer.AccessToken, cancellationToken);

            var stored = auth.Provider == MetaProvider ? answer.AccessToken : answer.RefreshToken;

            if (string.IsNullOrEmpty(stored))
                throw new ConnectorException("The provider sent no refresh token. Remove Milvaion's access in the account's settings and sign in again.");

            var account = await AccountOfAsync(client, answer.AccessToken, cancellationToken);
            var slot = SlotOf(auth);
            var secretName = SecretNameOf(connection);

            await SaveSecretAsync(dbContext, connection.ProjectId, secretName, stored, $"Signed in to {connector.Name}{(account == null ? string.Empty : $" as {account}")} for the connection '{connection.Name}'. Kept by Milvaion; sign in again to change it.", cancellationToken);

            connection.Auth = auth.Key;
            connection.Secrets = new Dictionary<string, string> { [slot] = secretName };
            connection.AccountName = account;
            connection.SignInError = null;

            await dbContext.SaveChangesAsync(cancellationToken);

            await store.DeleteAsync(_tokenPrefix + connection.Id, cancellationToken);
            await CacheAsync(connection.Id, answer, cancellationToken);

            return Outcome(saved, "connected", connection.Name);
        }
        catch (ConnectorException ex)
        {
            return Outcome(saved, "failed", ex.Message);
        }
    }

    /// <inheritdoc/>
    public async Task<string> GetAccessTokenAsync(ConnectorConnection connection, ConnectorAuth auth, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connection.Secrets?.GetValueOrDefault(SlotOf(auth))))
            throw new ConnectorException($"The connection '{connection.Name}' is not signed in. Sign in on the Connectors page.");

        if (await CachedAsync(connection.Id, cancellationToken) is { } cached)
            return cached;

        var lockKey = _lockPrefix + connection.Id;
        var holder = Guid.NewGuid().ToString("N");

        // One instance refreshes; a provider that turns its refresh tokens over would refuse the second.
        for (var attempt = 0; !await store.TrySetAsync(lockKey, holder, _lockTime, cancellationToken); attempt++)
        {
            if (attempt >= 50)
                throw new ConnectorException("The access token is being refreshed elsewhere and did not come in time.");

            await Task.Delay(TimeSpan.FromMilliseconds(100), timeProvider, cancellationToken);

            if (await CachedAsync(connection.Id, cancellationToken) is { } other)
                return other;
        }

        try
        {
            return await RefreshAsync(connection, auth, cancellationToken);
        }
        finally
        {
            await store.DeleteIfEqualsAsync(lockKey, holder, CancellationToken.None);
        }
    }

    private async Task<string> RefreshAsync(ConnectorConnection connection, ConnectorAuth auth, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MilvaionDbContext>();

        var secretName = connection.Secrets[SlotOf(auth)];
        var secret = await dbContext.Secrets.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                            .AsTracking().FirstOrDefaultAsync(s => s.ProjectId == connection.ProjectId && s.Name == secretName, cancellationToken)
                     ?? throw new ConnectorException($"The secret '{secretName}' of the connection '{connection.Name}' was deleted. Sign in again.");

        if (!cipher.IsConfigured)
            throw new ConnectorException("Database secrets are not enabled, so the sign-in cannot be read.");

        var stored = cipher.Decrypt(secret.EncryptedValue, secret.KeyId, ISecretCipher.ContextFor(connection.ProjectId, secretName));
        var client = ClientOf(auth);

        TokenAnswer answer;

        try
        {
            answer = auth.Provider == MetaProvider
                ? await ExchangeMetaAsync(auth, client, stored, cancellationToken)
                : await RequestTokenAsync(auth, client, cancellationToken, ("grant_type", "refresh_token"), ("refresh_token", stored));
        }
        catch (SignInRevokedException ex)
        {
            var message = $"Sign in again: {ex.Message}";

            await dbContext.ConnectorConnections.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                                .Where(c => c.Id == connection.Id)
                                                .ExecuteUpdateAsync(s => s.SetProperty(c => c.SignInError, Short(message, 500)), CancellationToken.None);

            throw new ConnectorException($"The sign-in of the connection '{connection.Name}' is no longer valid. {message}");
        }

        // A new refresh token (or Meta's new long-lived token) replaces the old one.
        var next = auth.Provider == MetaProvider ? answer.AccessToken : answer.RefreshToken;

        if (!string.IsNullOrEmpty(next) && next != stored)
        {
            var (encrypted, keyId) = cipher.Encrypt(next, ISecretCipher.ContextFor(connection.ProjectId, secretName));

            secret.EncryptedValue = encrypted;
            secret.KeyId = keyId;
        }

        if (connection.SignInError != null)
            await dbContext.ConnectorConnections.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName])
                                                .Where(c => c.Id == connection.Id)
                                                .ExecuteUpdateAsync(s => s.SetProperty(c => c.SignInError, (string)null), CancellationToken.None);

        await dbContext.SaveChangesAsync(CancellationToken.None);
        await CacheAsync(connection.Id, answer, cancellationToken);

        return answer.AccessToken;
    }

    private ConnectorOAuthClient ClientOf(ConnectorAuth auth)
    {
        if (string.IsNullOrWhiteSpace(auth.Provider))
            throw new ConnectorException("The sign-in names no OAuth provider.");

        return options.Value.Providers?.GetValueOrDefault(auth.Provider) is { ClientId: { Length: > 0 }, ClientSecret: { Length: > 0 } } client
            ? client.WithDefaults(auth.Provider)
            : throw new ConnectorException($"This server has no OAuth client for '{auth.Provider}'. An administrator sets MilvaionConfig:Connectors:OAuth:Providers:{auth.Provider}:ClientId and ClientSecret.");
    }

    /// <summary>
    /// The secret slot that holds the stored token: the scheme's first one.
    /// </summary>
    public static string SlotOf(ConnectorAuth auth) => auth.Secrets.FirstOrDefault()?.Name ?? "refreshToken";

    /// <summary>
    /// Name of the project secret a connection's sign-in is kept in.
    /// </summary>
    public static string SecretNameOf(ConnectorConnection connection)
    {
        var name = $"connector-{connection.Name}-oauth";

        return name.Length <= 100 ? name : $"connector-oauth-{connection.Id:N}";
    }

    private async Task<TokenAnswer> RequestTokenAsync(ConnectorAuth auth, ConnectorOAuthClient client, CancellationToken cancellationToken, params (string Name, string Value)[] fields)
    {
        if (CheckUrl(client.TokenUrl) is { } problem)
            throw new ConnectorException($"Token address of '{auth.Provider}': {problem}");

        using var request = new HttpRequestMessage(HttpMethod.Post, client.TokenUrl)
        {
            Content = new FormUrlEncodedContent([.. fields.Select(f => new KeyValuePair<string, string>(f.Name, f.Value)),
                                                 new("client_id", client.ClientId),
                                                 new("client_secret", client.ClientSecret)])
        };

        return await SendAsync(request, cancellationToken);
    }

    private async Task<TokenAnswer> ExchangeMetaAsync(ConnectorAuth auth, ConnectorOAuthClient client, string token, CancellationToken cancellationToken)
    {
        if (CheckUrl(client.TokenUrl) is { } problem)
            throw new ConnectorException($"Token address of '{auth.Provider}': {problem}");

        var query = $"grant_type=fb_exchange_token&client_id={Uri.EscapeDataString(client.ClientId)}&client_secret={Uri.EscapeDataString(client.ClientSecret)}&fb_exchange_token={Uri.EscapeDataString(token ?? string.Empty)}";

        using var request = new HttpRequestMessage(HttpMethod.Get, client.TokenUrl + (client.TokenUrl.Contains('?') ? '&' : '?') + query);

        return await SendAsync(request, cancellationToken);
    }

    private async Task<TokenAnswer> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        request.Headers.Accept.ParseAdd("application/json");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));

        JsonObject body;
        HttpStatusCode status;

        try
        {
            using var response = await httpClientFactory.CreateClient(ClientName).SendAsync(request, timeout.Token);

            status = response.StatusCode;
            body = ParseOrNull(await response.Content.ReadAsStringAsync(timeout.Token)) as JsonObject;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ConnectorException("The provider did not answer the token request in time.");
        }
        catch (HttpRequestException ex)
        {
            throw new ConnectorException($"The token request failed: {ex.Message}");
        }

        var accessToken = Text(body?["access_token"]);

        if ((int)status is >= 200 and < 300 && !string.IsNullOrEmpty(accessToken))
        {
            var expiresIn = body?["expires_in"] is JsonValue value && value.TryGetValue<long>(out var seconds) ? (int?)Math.Min(seconds, int.MaxValue)
                          : int.TryParse(Text(body?["expires_in"]), out var parsed) ? parsed : null;

            return new TokenAnswer(accessToken, Text(body?["refresh_token"]), expiresIn);
        }

        // Standard: invalid_grant. Meta: an error object with code 190 (the token expired or was taken back).
        var errorCode = Text(body?["error"]);
        var message = Text(body?["error_description"]) ?? Text((body?["error"] as JsonObject)?["message"]) ?? errorCode ?? $"status {(int)status}";
        var revoked = errorCode == "invalid_grant" || Text((body?["error"] as JsonObject)?["code"]) == "190";

        logger.LogWarning("An OAuth token request was refused with status {Status}", (int)status);

        throw revoked ? new SignInRevokedException(Short(message)) : new ConnectorException($"The provider refused the token request: {Short(message)}");
    }

    private async Task<string> AccountOfAsync(ConnectorOAuthClient client, string accessToken, CancellationToken cancellationToken)
    {
        if (CheckUrl(client.UserInfoUrl) != null || string.IsNullOrWhiteSpace(client.AccountProperty))
            return null;

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, client.UserInfoUrl);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));

            using var response = await httpClientFactory.CreateClient(ClientName).SendAsync(request, timeout.Token);

            if (!response.IsSuccessStatusCode)
                return null;

            var account = ParseOrNull(await response.Content.ReadAsStringAsync(timeout.Token)) is JsonObject info ? Text(info[client.AccountProperty]) : null;

            return account == null ? null : Short(account, 200);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Only a label.
            return null;
        }
    }

    private async Task SaveSecretAsync(MilvaionDbContext dbContext, int projectId, string name, string value, string description, CancellationToken cancellationToken)
    {
        var (encrypted, keyId) = cipher.Encrypt(value, ISecretCipher.ContextFor(projectId, name));

        var secret = await dbContext.Secrets.IgnoreQueryFilters([MilvaionDbContext.ProjectFilterName]).AsTracking().FirstOrDefaultAsync(s => s.ProjectId == projectId && s.Name == name, cancellationToken);

        if (secret == null)
        {
            dbContext.Secrets.Add(new ProjectSecret
            {
                Id = Guid.CreateVersion7(),
                ProjectId = projectId,
                Name = name,
                Description = Short(description, 500),
                EncryptedValue = encrypted,
                KeyId = keyId
            });
        }
        else
        {
            secret.EncryptedValue = encrypted;
            secret.KeyId = keyId;
            secret.Description = Short(description, 500);
        }
    }

    private async Task<string> CachedAsync(Guid connectionId, CancellationToken cancellationToken)
    {
        var text = await store.GetAsync(_tokenPrefix + connectionId, cancellationToken);

        var bar = text?.IndexOf('|') ?? -1;

        if (bar < 0)
            return null;

        try
        {
            return cipher.Decrypt(text[(bar + 1)..], text[..bar], TokenContext(connectionId));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    private async Task CacheAsync(Guid connectionId, TokenAnswer answer, CancellationToken cancellationToken)
    {
        // A token without a lifetime is used for an hour before it is refreshed.
        var lifetime = TimeSpan.FromSeconds(answer.ExpiresIn is > 0 ? answer.ExpiresIn.Value : 3600) - TimeSpan.FromMinutes(1);

        if (lifetime > _maxCacheTime)
            lifetime = _maxCacheTime;

        if (lifetime <= TimeSpan.Zero || !cipher.IsConfigured)
            return;

        var (encrypted, keyId) = cipher.Encrypt(answer.AccessToken, TokenContext(connectionId));

        await store.SetAsync(_tokenPrefix + connectionId, $"{keyId}|{encrypted}", lifetime, cancellationToken);
    }

    private static string TokenContext(Guid connectionId) => $"milvaion-connector-token:{connectionId:N}";

    private static ConnectorOAuthOutcome Outcome(SignInState state, string result, string detail)
    {
        detail = Short(detail, 300);

        if (string.IsNullOrEmpty(state.ReturnUrl))
            return new ConnectorOAuthOutcome(result == "connected", detail, null);

        var separator = state.ReturnUrl.Contains('?') ? '&' : '?';

        return new ConnectorOAuthOutcome(result == "connected", detail, $"{state.ReturnUrl}{separator}oauth={result}&{(result == "connected" ? "connection" : "message")}={Uri.EscapeDataString(detail)}");
    }

    private static string CheckUrl(string url) => string.IsNullOrWhiteSpace(url) ? "It is missing." : ConnectorRequestBuilder.CheckBaseUrl(url.Contains('?') ? url[..url.IndexOf('?')] : url);

    private static string RandomText() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    private static string Text(JsonNode node) => node is JsonValue value ? (value.TryGetValue<string>(out var text) ? text : value.ToJsonString()) : null;

    private static JsonNode ParseOrNull(string text)
    {
        try
        {
            return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Short(string text, int max = 200) => text == null ? null : (text.Length <= max ? text : text[..max]);

    private sealed class SignInRevokedException(string message) : Exception(message);
}
