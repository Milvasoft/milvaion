namespace Fulow.Application.Utils.Models.Options;

/// <summary>
/// OAuth clients that connector connections sign in with. See <c>FulowConfig:Connectors:OAuth</c> and
/// docs/v2/app-integrations.md. Each install brings its own clients: Fulow ships none.
/// </summary>
public class ConnectorOAuthOptions
{
    /// <summary>
    /// Configuration section.
    /// </summary>
    public const string SectionKey = "FulowConfig:Connectors:OAuth";

    /// <summary>
    /// The public address of this API, such as https://fulow.example.com. The address to register at the provider is
    /// this followed by <c>/api/v1/connectors/oauth/callback</c>. Empty uses the address the sign-in was started on.
    /// </summary>
    public string CallbackBaseUrl { get; set; }

    /// <summary>
    /// How long a started sign-in can be finished, in minutes.
    /// </summary>
    public int StateMinutes { get; set; } = 10;

    /// <summary>
    /// The clients by provider name, as connector definitions name them (google, meta, microsoft).
    /// </summary>
    public Dictionary<string, ConnectorOAuthClient> Providers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// An OAuth client registered at a provider, and the provider's addresses. google, meta and microsoft know their addresses.
/// </summary>
public class ConnectorOAuthClient
{
    /// <summary>Client id.</summary>
    public string ClientId { get; set; }

    /// <summary>Client secret. Set it through an environment variable or a secret store, not in a file.</summary>
    public string ClientSecret { get; set; }

    /// <summary>Where the user signs in. Default for google, meta and microsoft.</summary>
    public string AuthorizeUrl { get; set; }

    /// <summary>Where codes and refresh tokens are exchanged for access tokens. Default for google, meta and microsoft.</summary>
    public string TokenUrl { get; set; }

    /// <summary>An address that tells who signed in, read with the new token. Optional; default for google, meta and microsoft.</summary>
    public string UserInfoUrl { get; set; }

    /// <summary>The property of <see cref="UserInfoUrl"/>'s answer that names the account.</summary>
    public string AccountProperty { get; set; }

    /// <summary>
    /// The client with the addresses of a known provider filled in where they are not set.
    /// </summary>
    public ConnectorOAuthClient WithDefaults(string provider)
    {
        var known = provider?.ToLowerInvariant() switch
        {
            "google" => new ConnectorOAuthClient
            {
                AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth",
                TokenUrl = "https://oauth2.googleapis.com/token",
                UserInfoUrl = "https://openidconnect.googleapis.com/v1/userinfo",
                AccountProperty = "email",
            },
            "meta" => new ConnectorOAuthClient
            {
                AuthorizeUrl = "https://www.facebook.com/v21.0/dialog/oauth",
                TokenUrl = "https://graph.facebook.com/v21.0/oauth/access_token",
                UserInfoUrl = "https://graph.facebook.com/v21.0/me?fields=name",
                AccountProperty = "name",
            },
            "microsoft" => new ConnectorOAuthClient
            {
                AuthorizeUrl = "https://login.microsoftonline.com/common/oauth2/v2.0/authorize",
                TokenUrl = "https://login.microsoftonline.com/common/oauth2/v2.0/token",
                UserInfoUrl = "https://graph.microsoft.com/v1.0/me",
                AccountProperty = "userPrincipalName",
            },
            _ => new ConnectorOAuthClient()
        };

        return new ConnectorOAuthClient
        {
            ClientId = ClientId,
            ClientSecret = ClientSecret,
            AuthorizeUrl = string.IsNullOrWhiteSpace(AuthorizeUrl) ? known.AuthorizeUrl : AuthorizeUrl.Trim(),
            TokenUrl = string.IsNullOrWhiteSpace(TokenUrl) ? known.TokenUrl : TokenUrl.Trim(),
            UserInfoUrl = string.IsNullOrWhiteSpace(UserInfoUrl) ? known.UserInfoUrl : UserInfoUrl.Trim(),
            AccountProperty = string.IsNullOrWhiteSpace(AccountProperty) ? known.AccountProperty : AccountProperty.Trim(),
        };
    }
}
