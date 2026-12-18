using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Milvasoft.Interception.Interceptors.Logging;

namespace Fulow.Application.Connectors;

/// <summary>
/// A versioned set of actions of one service. Data only. See docs/v2/connectors.md.
/// </summary>
public sealed class ConnectorDefinition
{
    /// <summary>How definitions are written and read.</summary>
    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        MaxDepth = 256
    };

    /// <summary>Name jobs and connections use.</summary>
    public string Key { get; set; }

    /// <summary>Name shown to people.</summary>
    public string Name { get; set; }

    /// <summary>Version of the set of actions.</summary>
    public int Version { get; set; } = 1;

    /// <summary>What the connector is for.</summary>
    public string Description { get; set; }

    /// <summary>Icon name in the dashboard's icon font.</summary>
    public string Icon { get; set; }

    /// <summary>Base URL of connections that set none. Empty when every connection has its own.</summary>
    public string BaseUrl { get; set; }

    /// <summary>Settings a connection can have.</summary>
    public List<ConnectorField> Settings { get; set; } = [];

    /// <summary>How a connection can authenticate.</summary>
    public List<ConnectorAuth> Auth { get; set; } = [];

    /// <summary>Error rules of every action.</summary>
    public List<ConnectorErrorRule> Errors { get; set; } = [];

    /// <summary>The actions.</summary>
    public List<ConnectorAction> Actions { get; set; } = [];

    /// <summary>
    /// What a polling trigger can watch: an action that lists items, and where the items and their ids are.
    /// </summary>
    public List<ConnectorTrigger> Triggers { get; set; } = [];

    /// <summary>Whether the whole address is a secret, so a connection has no base URL.</summary>
    [JsonIgnore]
    public bool HasSecretUrl => BaseUrl?.StartsWith("${secret.", StringComparison.Ordinal) == true;
}

/// <summary>
/// A value a connection holds: a setting, or a slot for the name of a secret.
/// </summary>
public sealed class ConnectorField
{
    /// <summary>Name in templates.</summary>
    public string Name { get; set; }

    /// <summary>Label in the dashboard.</summary>
    public string Label { get; set; }

    /// <summary>Hint in the dashboard.</summary>
    public string Description { get; set; }

    /// <summary>Whether a connection must set it.</summary>
    public bool Required { get; set; }

    /// <summary>Value of a setting a connection leaves empty.</summary>
    public string Default { get; set; }
}

/// <summary>
/// How requests authenticate. Values are templates of <c>${secret.x}</c> and <c>${setting.x}</c>.
/// </summary>
public sealed class ConnectorAuth
{
    /// <summary>Name of the scheme within the connector.</summary>
    public string Key { get; set; }

    /// <summary>Label in the dashboard.</summary>
    public string Label { get; set; }

    /// <summary>Kind of authentication.</summary>
    public ConnectorAuthType Type { get; set; }

    /// <summary>Token, API key, user name or refresh token.</summary>
    public string Credential { get; set; }

    /// <summary>Password of basic authentication.</summary>
    [LogMasked]
    public string Secret { get; set; }

    /// <summary>Header, query parameter or cookie of an API key.</summary>
    public string KeyName { get; set; }

    /// <summary>Where the API key goes: Header, Query or Cookie.</summary>
    public string KeyLocation { get; set; }

    /// <summary>OAuth 2 token endpoint.</summary>
    public string TokenUrl { get; set; }

    /// <summary>OAuth 2 client id.</summary>
    public string ClientId { get; set; }

    /// <summary>OAuth 2 client secret.</summary>
    [LogMasked]
    public string ClientSecret { get; set; }

    /// <summary>OAuth 2 scopes.</summary>
    public List<string> Scopes { get; set; }

    /// <summary>
    /// For <see cref="ConnectorAuthType.OAuth2"/>: the OAuth client of the server that signs in, by name, such as google or
    /// meta (<c>FulowConfig:Connectors:OAuth:Providers</c>). The sign-in and token addresses are the provider's, from the
    /// server's settings, never the connector's: the client secret goes only there. Meta has no refresh tokens: its
    /// long-lived token is exchanged for a new one instead.
    /// </summary>
    public string Provider { get; set; }

    /// <summary>For <see cref="ConnectorAuthType.OAuth2"/>: more query parameters of the sign-in address, such as access_type=offline.</summary>
    public Dictionary<string, string> AuthorizeParams { get; set; }

    /// <summary>Secret slots the scheme needs.</summary>
    public List<ConnectorField> Secrets { get; set; } = [];
}

/// <summary>
/// Kind of authentication.
/// </summary>
public enum ConnectorAuthType
{
    /// <summary>Nothing is sent.</summary>
    None,

    /// <summary>Authorization header with a token.</summary>
    Bearer,

    /// <summary>User name and password.</summary>
    Basic,

    /// <summary>Key in a header, query parameter or cookie.</summary>
    ApiKey,

    /// <summary>OAuth 2 client credentials.</summary>
    ClientCredentials,

    /// <summary>OAuth 2 refresh token.</summary>
    RefreshToken,

    /// <summary>The secret is part of the URL.</summary>
    Url,

    /// <summary>
    /// OAuth 2 sign-in (authorization code with PKCE). The server keeps the refresh token as a project secret and puts a
    /// fresh access token in each request, so the worker never holds the refresh token. See docs/v2/app-integrations.md.
    /// </summary>
    OAuth2
}

/// <summary>
/// Something new a connector can be watched for, such as new e-mails: a listing action and where its items are.
/// </summary>
public sealed class ConnectorTrigger
{
    /// <summary>Name, unique in the connector.</summary>
    public string Name { get; set; }

    /// <summary>Label.</summary>
    public string Label { get; set; }

    /// <summary>What it watches.</summary>
    public string Description { get; set; }

    /// <summary>The action that lists the items.</summary>
    public string Action { get; set; }

    /// <summary>Input of the action, which the trigger's own input can add to.</summary>
    public JsonObject Input { get; set; }

    /// <summary>Where the list is in the answer, such as data. Empty: the answer is the list.</summary>
    public string ItemsPath { get; set; }

    /// <summary>Where an item's id is, such as id.</summary>
    public string IdPath { get; set; } = "id";
}

/// <summary>
/// One request a connector can make.
/// </summary>
public sealed class ConnectorAction
{
    /// <summary>Name jobs use.</summary>
    public string Name { get; set; }

    /// <summary>Name shown to people.</summary>
    public string Title { get; set; }

    /// <summary>What the action does.</summary>
    public string Description { get; set; }

    /// <summary>JSON Schema of the input.</summary>
    public JsonObject InputSchema { get; set; } = [];

    /// <summary>JSON Schema of the result. Informational.</summary>
    public JsonObject OutputSchema { get; set; }

    /// <summary>Request template.</summary>
    public ConnectorRequest Request { get; set; } = new();

    /// <summary>Retries. None when empty.</summary>
    public ConnectorRetry Retry { get; set; }
}

/// <summary>
/// Request template of an action.
/// </summary>
public sealed class ConnectorRequest
{
    /// <summary>HTTP method.</summary>
    public string Method { get; set; } = "GET";

    /// <summary>Path below the base URL.</summary>
    public string Path { get; set; }

    /// <summary>Query parameters.</summary>
    public Dictionary<string, string> Query { get; set; } = [];

    /// <summary>Headers.</summary>
    public Dictionary<string, string> Headers { get; set; } = [];

    /// <summary>How the body is sent.</summary>
    public ConnectorBodyType BodyType { get; set; } = ConnectorBodyType.Json;

    /// <summary>Body. Null sends none.</summary>
    public JsonNode Body { get; set; }
}

/// <summary>
/// How a body is sent.
/// </summary>
public enum ConnectorBodyType
{
    /// <summary>As JSON.</summary>
    Json,

    /// <summary>URL encoded.</summary>
    Form,

    /// <summary>As plain text: the body is one text.</summary>
    Text,

    /// <summary>As a JSON Patch document. Operations whose value comes from an input that is not given are left out.</summary>
    JsonPatch
}

/// <summary>
/// Retries of an action.
/// </summary>
public sealed class ConnectorRetry
{
    /// <summary>Retries after the first attempt.</summary>
    public int MaxRetries { get; set; }

    /// <summary>Statuses that are retried.</summary>
    public List<int> StatusCodes { get; set; } = [429, 503];

    /// <summary>Whether timeouts and connection errors are retried. Only for requests that can be repeated.</summary>
    public bool OnConnectionError { get; set; }
}

/// <summary>
/// Recognises a failed response.
/// </summary>
public sealed class ConnectorErrorRule
{
    /// <summary>Statuses the rule applies to. Any when empty.</summary>
    public List<int> StatusCodes { get; set; }

    /// <summary>Path in the JSON body that must have <see cref="Value"/>.</summary>
    public string JsonPath { get; set; }

    /// <summary>The value, as text. Without one the rule applies when the path is there and not null.</summary>
    public string Value { get; set; }

    /// <summary>Whether a retry cannot help.</summary>
    public bool Permanent { get; set; }

    /// <summary>Path of the message in the JSON body.</summary>
    public string MessagePath { get; set; }
}
