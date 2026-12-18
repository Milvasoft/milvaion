using Fulow.Application.Interfaces.Secrets;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Fulow.Application.Connectors;

/// <summary>
/// A connector job cannot be turned into a request. The occurrence fails and nothing is published, as for a missing secret.
/// </summary>
public class ConnectorException(string message) : SecretResolutionException(message);

/// <summary>
/// What a connection adds to an action.
/// </summary>
public sealed record ConnectorConnectionSettings
{
    /// <summary>Base URL. Empty uses the connector's.</summary>
    public string BaseUrl { get; init; }

    /// <summary>Key of the auth scheme.</summary>
    public string Auth { get; init; }

    /// <summary>Settings by name.</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    /// <summary>Names of project secrets by slot.</summary>
    public IReadOnlyDictionary<string, string> Secrets { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Turns an action and its input into the job data of the HTTP worker. Secrets are references in the result.
/// </summary>
/// <remarks>
/// The definition decides every name and the connection decides the target. Input only fills in values, and cannot bring
/// in secret references.
/// </remarks>
public sealed partial class ConnectorRequestBuilder
{
    // Relaxed escaping: an escaped character inside a secret reference would stop it from being recognised.
    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, MaxDepth = 256 };

    private const int _maxInputBytes = 1024 * 1024;
    private const int _maxResponseLength = 100_000;

    // Headers that HTTP, the authentication or a proxy on the way own.
    private static readonly HashSet<string> _reservedHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Authorization", "Connection", "Content-Length", "Content-Type", "Cookie", "Expect", "Forwarded", "Host", "Keep-Alive", "Set-Cookie", "TE",
        "Trailer", "Transfer-Encoding", "Upgrade", "Via", "X-Real-IP", "X-HTTP-Method-Override"
    };

    private readonly ConnectorDefinition _connector;
    private readonly ConnectorAction _action;
    private readonly ConnectorConnectionSettings _connection;
    private readonly JsonObject _input;
    private readonly HashSet<string> _references = new(StringComparer.Ordinal);
    private readonly string _accessToken;

    private ConnectorRequestBuilder(ConnectorDefinition connector, ConnectorAction action, ConnectorConnectionSettings connection, JsonObject input, string accessToken)
    {
        _connector = connector;
        _action = action;
        _connection = connection;
        _input = input;
        _accessToken = accessToken;
    }

    [GeneratedRegex(@"\$\{(?<root>input|setting|secret|new)\.(?<name>[A-Za-z0-9_-]{1,100})\}", RegexOptions.CultureInvariant)]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex(@"^[A-Za-z0-9!#$%&'*+.^_`|~-]{1,100}\z", RegexOptions.CultureInvariant)]
    private static partial Regex HeaderNamePattern();

    /// <summary>
    /// Whether a definition may set the header.
    /// </summary>
    public static bool IsHeaderAllowed(string name) => name != null && HeaderNamePattern().IsMatch(name) && !_reservedHeaders.Contains(name)
                                                       && !name.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase)
                                                       && !name.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The problem of a base URL, or null.
    /// </summary>
    public static string CheckBaseUrl(string baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl))
            return "A base URL is required.";

        if (baseUrl.Contains("{{", StringComparison.Ordinal) || baseUrl.Contains("${", StringComparison.Ordinal) || baseUrl.Any(char.IsControl))
            return "The base URL cannot hold placeholders or secret references.";

        return Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
               && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
               && string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment)
            ? null
            : "The base URL must be an absolute http or https address without a user name, query or fragment.";
    }

    /// <summary>
    /// Builds the job data of the HTTP worker.
    /// </summary>
    /// <param name="connector">The connector.</param>
    /// <param name="action">Its action.</param>
    /// <param name="connection">The connection.</param>
    /// <param name="input">Input of the action.</param>
    /// <param name="withRetry">False when something else owns the retries.</param>
    /// <param name="accessToken">For an <see cref="ConnectorAuthType.OAuth2"/> connection: the access token the server got
    /// with its refresh token. It is the only plain secret the result can hold, and only in the worker's copy.</param>
    /// <exception cref="ConnectorException">The request cannot be built. The message holds no input values.</exception>
    public static string Build(ConnectorDefinition connector, ConnectorAction action, ConnectorConnectionSettings connection, JsonNode input, bool withRetry = true, string accessToken = null)
    {
        if (input is not null and not JsonObject)
            throw new ConnectorException("The input of a connector action must be a JSON object.");

        return new ConnectorRequestBuilder(connector, action, connection, input as JsonObject ?? [], accessToken).Build(withRetry);
    }

    /// <summary>
    /// The auth scheme a connection uses, or null when the connector has none.
    /// </summary>
    /// <exception cref="ConnectorException">The connector has no such scheme.</exception>
    public static ConnectorAuth AuthOf(ConnectorDefinition connector, ConnectorConnectionSettings connection)
        => connector.Auth.Count == 0 ? null : connector.Auth.Find(a => a.Key == connection.Auth) ?? throw new ConnectorException("The connection uses an authentication the connector does not have.");

    private string Build(bool withRetry)
    {
        CheckInput();

        var (url, hasSecretInUrl) = BuildUrl();

        var data = new JsonObject
        {
            ["url"] = url,
            ["method"] = _action.Request.Method.ToUpperInvariant(),

            // A redirect would take the request, and its key, to another host.
            ["followRedirects"] = false,
            ["hideUrl"] = hasSecretInUrl,
            ["resultFormat"] = "Body",
            ["maxResponseLength"] = _maxResponseLength
        };

        if (RenderMap(_action.Request.Query) is { Count: > 0 } query)
            data["queryParameters"] = query;

        if (RenderHeaders() is { Count: > 0 } headers)
            data["headers"] = headers;

        if (BuildBody() is { } body)
            data["body"] = body;

        if (BuildAuth() is { } auth)
            data["authentication"] = auth;

        if (withRetry && _action.Retry is { MaxRetries: > 0 } retry)
        {
            data["retryPolicy"] = new JsonObject
            {
                ["maxRetries"] = retry.MaxRetries,
                ["retryOnStatusCodes"] = new JsonArray([.. retry.StatusCodes.Select(c => (JsonNode)c)]),
                ["retryOnTimeout"] = retry.OnConnectionError,
                ["retryOnConnectionError"] = retry.OnConnectionError
            };
        }

        if (_connector.Errors.Count > 0)
            data["errorRules"] = JsonSerializer.SerializeToNode(_connector.Errors, _jsonOptions);

        var result = data.ToJsonString(_jsonOptions);

        // Catches a reference that came together out of input and the text around it.
        if (SecretReferences.Find(result).Any(r => !_references.Contains(r)))
            throw new ConnectorException("The input creates a secret reference, which it may not do.");

        return result;
    }

    private void CheckInput()
    {
        if (ContainsReference(_input))
            throw new ConnectorException("The input holds a secret reference. Secrets of a connector action come from its connection.");

        if (Encoding.UTF8.GetByteCount(_input.ToJsonString(_jsonOptions)) > _maxInputBytes)
            throw new ConnectorException("The input is larger than 1 MB.");

        if (ConnectorSchema.Validate(_input, _action.InputSchema) is { } problem)
            throw new ConnectorException($"The input is not valid: {problem}");
    }

    private (string Url, bool HasSecret) BuildUrl()
    {
        // The whole address is a secret, as for incoming webhooks. Nothing is added to it.
        if (_connector.HasSecretUrl)
            return (Secret(PlaceholderPattern().Match(_connector.BaseUrl).Groups["name"].Value), true);

        var baseUrl = (string.IsNullOrWhiteSpace(_connection.BaseUrl) ? _connector.BaseUrl : _connection.BaseUrl)?.TrimEnd('/');

        if (CheckBaseUrl(baseUrl) is { } problem)
            throw new ConnectorException(problem);

        var path = BuildPath();
        var url = baseUrl + path;

        // References are opaque here; a stand-in lets the rest be parsed as it will be sent.
        if (!Uri.TryCreate(SecretReferences.Pattern.Replace(url, "x"), UriKind.Absolute, out var actual) || !IsBelow(actual, new Uri(baseUrl)))
            throw new ConnectorException("The request would not go to the address of the connection.");

        return (url, _references.Count > 0);
    }

    private static bool IsBelow(Uri actual, Uri expected)
    {
        if (Uri.Compare(actual, expected, UriComponents.SchemeAndServer | UriComponents.UserInfo, UriFormat.UriEscaped, StringComparison.OrdinalIgnoreCase) != 0)
            return false;

        if (actual.Query.Length > 0 || actual.Fragment.Length > 0)
            return false;

        var root = expected.AbsolutePath.TrimEnd('/');

        return actual.AbsolutePath == root || actual.AbsolutePath.StartsWith(root + "/", StringComparison.Ordinal);
    }

    private string BuildPath()
    {
        var template = _action.Request.Path;

        if (string.IsNullOrEmpty(template))
            return string.Empty;

        if (!template.StartsWith('/'))
            throw new ConnectorException("The path of the action must start with '/'.");

        return string.Join('/', template.Split('/').Select(segment =>
        {
            var rendered = PlaceholderPattern().Replace(segment, match => match.Groups["root"].Value == "secret" ? Secret(match.Groups["name"].Value) : PathValue(match));

            // A server treats an encoded dot like a plain one.
            return Uri.UnescapeDataString(rendered) is "." or ".." ? throw new ConnectorException("A value cannot be used in the path.") : rendered;
        }));
    }

    private string PathValue(Match match)
    {
        var value = Text(match);

        if (string.IsNullOrEmpty(value) || value.Any(char.IsControl))
            throw new ConnectorException($"'{match.Groups["name"].Value}' is empty or holds control characters, and cannot be used in the path.");

        return Uri.EscapeDataString(value);
    }

    private JsonObject RenderMap(Dictionary<string, string> templates)
    {
        var result = new JsonObject();

        foreach (var (name, template) in templates ?? [])
        {
            if (RenderText(template) is { } value)
                result[name] = value is JsonArray array ? string.Join(',', array.Select(ToText)) : ToText(value);
        }

        return result;
    }

    private JsonObject RenderHeaders()
    {
        var headers = RenderMap(_action.Request.Headers);

        foreach (var (name, value) in headers)
        {
            if (!IsHeaderAllowed(name))
                throw new ConnectorException($"The connector may not set the header '{name}'.");

            if (value!.GetValue<string>().Any(c => c is < ' ' or > '~'))
                throw new ConnectorException($"The value of the header '{name}' holds characters a header cannot have.");
        }

        return headers;
    }

    private JsonObject BuildBody()
    {
        if (_action.Request.Body is null || Render(_action.Request.Body) is not { } content)
            return null;

        if (_action.Request.BodyType == ConnectorBodyType.Json)
            return new JsonObject { ["type"] = "Json", ["content"] = content };

        if (_action.Request.BodyType == ConnectorBodyType.JsonPatch)
            return new JsonObject { ["type"] = "Json", ["content"] = BuildPatch(content), ["contentTypeOverride"] = "application/json-patch+json" };

        if (_action.Request.BodyType == ConnectorBodyType.Text)
            return new JsonObject { ["type"] = "Text", ["content"] = ToText(content) };

        if (content is not JsonObject fields)
            throw new ConnectorException("A form body must be an object.");

        var form = new JsonObject();

        foreach (var (name, value) in fields)
            form[name] = ToText(value);

        return new JsonObject { ["type"] = "FormUrlEncoded", ["formData"] = form };
    }

    private static JsonArray BuildPatch(JsonNode content)
    {
        if (content is not JsonArray operations)
            throw new ConnectorException("A JSON Patch body must be a list of operations.");

        // An input that is not given leaves its operation without a value.
        var given = operations.OfType<JsonObject>().Where(o => o["op"]?.GetValue<string>() is not ("add" or "replace") || o.ContainsKey("value")).ToList();

        if (given.Count == 0)
            throw new ConnectorException("Give at least one field to change.");

        return new JsonArray([.. given.Select(o => o.DeepClone())]);
    }

    private JsonObject BuildAuth()
    {
        if (_connector.Auth.Count == 0)
            return null;

        var auth = AuthOf(_connector, _connection);

        if (auth.Type is ConnectorAuthType.None or ConnectorAuthType.Url)
            return null;

        // The server refreshed the token; the refresh token and the client secret stay with it.
        if (auth.Type == ConnectorAuthType.OAuth2)
        {
            if (string.IsNullOrEmpty(_accessToken) || _accessToken.Any(c => c is < '!' or > '~'))
                throw new ConnectorException("The connection is not signed in. Sign in on the Connectors page.");

            return new JsonObject { ["type"] = "Bearer", ["credential"] = _accessToken };
        }

        var data = new JsonObject
        {
            ["type"] = auth.Type switch
            {
                ConnectorAuthType.Bearer => "Bearer",
                ConnectorAuthType.Basic => "Basic",
                ConnectorAuthType.ApiKey => "ApiKey",
                _ => "OAuth2"
            }
        };

        foreach (var (name, template) in new[] { ("credential", auth.Credential), ("secret", auth.Secret), ("keyName", auth.KeyName), ("clientId", auth.ClientId), ("clientSecret", auth.ClientSecret) })
        {
            if (template is not null)
                data[name] = AuthValue(template);
        }

        if (auth.Type == ConnectorAuthType.ApiKey)
        {
            data["keyLocation"] = auth.KeyLocation ?? "Header";

            var keyName = data["keyName"]?.GetValue<string>();

            // Some services, such as Linear, take the bare key in Authorization. The key is the authentication, so it may.
            if (data["keyLocation"]!.GetValue<string>() == "Header" && !string.Equals(keyName, "Authorization", StringComparison.OrdinalIgnoreCase) && !IsHeaderAllowed(keyName))
                throw new ConnectorException("The API key cannot be sent in that header.");
        }

        if (auth.Type is ConnectorAuthType.ClientCredentials or ConnectorAuthType.RefreshToken)
        {
            var tokenUrl = AuthValue(auth.TokenUrl ?? string.Empty);

            if (CheckBaseUrl(tokenUrl) is { } problem)
                throw new ConnectorException($"Token URL: {problem}");

            data["grantType"] = auth.Type.ToString();
            data["tokenUrl"] = tokenUrl;

            if (auth.Scopes is { Count: > 0 } scopes)
                data["scopes"] = new JsonArray([.. scopes.Select(s => (JsonNode)s)]);
        }

        return data;
    }

    private string AuthValue(string template) => PlaceholderPattern().Replace(template, match => match.Groups["root"].Value switch
    {
        "secret" => Secret(match.Groups["name"].Value),
        "setting" => Setting(match.Groups["name"].Value) ?? string.Empty,
        _ => throw new ConnectorException("Input and generated values cannot be part of the authentication.")
    });

    /// <summary>
    /// The template with its placeholders filled in. Null when its only placeholder has no value.
    /// </summary>
    private JsonNode Render(JsonNode template)
    {
        switch (template)
        {
            case JsonObject obj:
                var rendered = new JsonObject();

                foreach (var (name, value) in obj)
                {
                    if (value is null)
                        rendered[name] = null;
                    else if (Render(value) is { } item)
                        rendered[name] = item;
                }

                return rendered;

            case JsonArray array:
                return new JsonArray([.. array.Select(Render).Where(item => item is not null)]);

            case JsonValue value when value.GetValueKind() == JsonValueKind.String:
                return RenderText(value.GetValue<string>());

            default:
                return template?.DeepClone();
        }
    }

    private JsonNode RenderText(string template)
    {
        var first = PlaceholderPattern().Match(template);

        if (!first.Success || first.Length != template.Length)
            return JsonValue.Create(PlaceholderPattern().Replace(template, Text));

        var name = first.Groups["name"].Value;

        return first.Groups["root"].Value switch
        {
            "input" => _input.TryGetPropertyValue(name, out var value) ? value?.DeepClone() : null,
            "setting" => Setting(name) is { } setting ? JsonValue.Create(setting) : null,
            "new" => JsonValue.Create(NewValue(name)),
            _ => throw SecretNotAllowed()
        };
    }

    private string Text(Match match)
    {
        var name = match.Groups["name"].Value;

        return match.Groups["root"].Value switch
        {
            "input" => _input.TryGetPropertyValue(name, out var value) ? ToText(value) : string.Empty,
            "setting" => Setting(name) ?? string.Empty,
            "new" => NewValue(name),
            _ => throw SecretNotAllowed()
        };
    }

    /// <summary>
    /// A value made when the request is built: <c>${new.uuid}</c> is a new id, for APIs that want a client-made id
    /// to drop duplicate deliveries. The request is built once, so its retries send the same id.
    /// </summary>
    private static string NewValue(string name) => name switch
    {
        "uuid" => Guid.NewGuid().ToString(),
        _ => throw new ConnectorException($"'new.{name}' is not a value that can be made; use new.uuid.")
    };

    private static ConnectorException SecretNotAllowed() => new("A secret can only be part of the path or the authentication.");

    private string Setting(string name)
    {
        var field = _connector.Settings.Find(s => s.Name == name) ?? throw new ConnectorException($"The connector has no setting '{name}'.");
        var value = _connection.Settings.TryGetValue(name, out var set) && !string.IsNullOrWhiteSpace(set) ? set : field.Default;

        if (string.IsNullOrWhiteSpace(value) && field.Required)
            throw new ConnectorException($"The connection does not set '{field.Label ?? name}'.");

        if (value != null && (SecretReferences.ContainsReference(value) || value.Any(char.IsControl)))
            throw new ConnectorException($"The setting '{field.Label ?? name}' is not valid.");

        return value;
    }

    private string Secret(string slot)
    {
        if (!_connection.Secrets.TryGetValue(slot, out var secretName) || string.IsNullOrWhiteSpace(secretName))
            throw new ConnectorException($"The connection names no secret for '{slot}'.");

        // Only the project's own secrets, never environment variables or a vault.
        var reference = $"db:{secretName}";

        _references.Add(reference);

        return SecretReferences.Format(reference);
    }

    private static string ToText(JsonNode node) => node switch
    {
        null => string.Empty,
        JsonValue value when value.GetValueKind() == JsonValueKind.String => value.GetValue<string>(),
        _ => node.ToJsonString(_jsonOptions)
    };

    private static bool ContainsReference(JsonNode node) => node switch
    {
        JsonObject obj => obj.Any(p => SecretReferences.ContainsReference(p.Key) || ContainsReference(p.Value)),
        JsonArray array => array.Any(ContainsReference),
        JsonValue value => value.GetValueKind() == JsonValueKind.String && SecretReferences.ContainsReference(value.GetValue<string>()),
        _ => false
    };
}
