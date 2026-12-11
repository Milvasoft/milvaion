using Milvaion.Application.Connectors;

namespace Milvaion.Application.Interfaces;

/// <summary>
/// Signs connector connections in with OAuth 2 and gives out their access tokens. The refresh token is a project secret
/// that only the API reads; workers get an access token in the request and nothing else.
/// </summary>
public interface IConnectorOAuthService
{
    /// <summary>
    /// Path of the address the provider sends the user back to.
    /// </summary>
    const string CallbackPath = "/api/v1/connectors/oauth/callback";

    /// <summary>
    /// Starts a sign-in and returns the address of the provider's sign-in page.
    /// </summary>
    /// <param name="connection">The connection, of the current project.</param>
    /// <param name="auth">Its OAuth 2 scheme.</param>
    /// <param name="callbackBaseUrl">Public address of the API.</param>
    /// <param name="returnUrl">Where the user goes after the sign-in.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <exception cref="ConnectorException">The server has no client for the provider, or secrets cannot be stored.</exception>
    Task<string> StartAsync(ConnectorConnection connection, ConnectorAuth auth, string callbackBaseUrl, string returnUrl, CancellationToken cancellationToken = default);

    /// <summary>
    /// Finishes a sign-in: checks the state, exchanges the code and stores the token.
    /// </summary>
    /// <returns>The outcome; null when the state is unknown or was used.</returns>
    Task<ConnectorOAuthOutcome> CompleteAsync(string state, string code, string error, CancellationToken cancellationToken = default);

    /// <summary>
    /// A valid access token of a signed-in connection: from the cache, or refreshed with the stored token.
    /// </summary>
    /// <exception cref="ConnectorException">The connection is not signed in, or the provider refused the refresh.</exception>
    Task<string> GetAccessTokenAsync(ConnectorConnection connection, ConnectorAuth auth, CancellationToken cancellationToken = default);
}

/// <summary>
/// How a sign-in ended.
/// </summary>
/// <param name="Connected">Whether the connection is signed in.</param>
/// <param name="Message">The connection's name, or why it failed.</param>
/// <param name="RedirectUrl">Where the user goes next, with the outcome in its query; null when the sign-in named no page.</param>
public sealed record ConnectorOAuthOutcome(bool Connected, string Message, string RedirectUrl);
