using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Milvaion.Application.Connectors;

/// <summary>
/// The document cannot be imported. The message says why.
/// </summary>
public class OpenApiImportException(string message) : Exception(message);

/// <summary>
/// Turns an OpenAPI 3 document, JSON or YAML, into a connector: one action per operation.
/// </summary>
/// <remarks>
/// A document can come from anybody, so everything about it is limited: its size and depth, the number of operations,
/// how often a <c>$ref</c> is followed and how large the schemas become once the references are inlined. A
/// <c>$ref</c> must point into the document itself.
/// </remarks>
public sealed partial class OpenApiImporter
{
    /// <summary>Largest document.</summary>
    public const int MaxDocumentBytes = 5 * 1024 * 1024;

    /// <summary>Deepest nesting of the document.</summary>
    public const int MaxDepth = 64;

    /// <summary>Most operations.</summary>
    public const int MaxOperations = 500;

    /// <summary>Most <c>$ref</c>s followed in all.</summary>
    public const int MaxReferences = 2_000;

    /// <summary>Most schema nodes after the references are inlined.</summary>
    public const int MaxSchemaNodes = 20_000;

    private static readonly string[] _methods = ["get", "post", "put", "patch", "delete"];

    private readonly JsonObject _document;
    private int _references;
    private int _nodes;

    private OpenApiImporter(JsonObject document) => _document = document;

    [GeneratedRegex(@"^[a-z0-9][a-z0-9._-]{0,99}\z", RegexOptions.CultureInvariant)]
    private static partial Regex KeyPattern();

    [GeneratedRegex(@"\{([^{}/]+)\}", RegexOptions.CultureInvariant)]
    private static partial Regex PathParameterPattern();

    [GeneratedRegex(@"[^A-Za-z0-9_-]+", RegexOptions.CultureInvariant)]
    private static partial Regex UnsafeNameCharacters();

    /// <summary>
    /// Whether <paramref name="key"/> can name an imported connector.
    /// </summary>
    public static bool IsValidKey(string key) => key != null && KeyPattern().IsMatch(key) && BuiltInConnectors.Find(key) is null;

    /// <summary>
    /// Reads the document.
    /// </summary>
    /// <param name="document">The document, JSON or YAML.</param>
    /// <param name="key">Key of the connector.</param>
    /// <param name="name">Name of the connector. The title of the document when empty.</param>
    /// <exception cref="OpenApiImportException">The document cannot be imported.</exception>
    public static ConnectorDefinition Import(string document, string key, string name = null)
    {
        if (!IsValidKey(key))
            throw new OpenApiImportException("The key may contain lower case letters, digits, '.', '-' and '_', and cannot be that of a built-in connector.");

        if (string.IsNullOrWhiteSpace(document))
            throw new OpenApiImportException("The document is empty.");

        if (Encoding.UTF8.GetByteCount(document) > MaxDocumentBytes)
            throw new OpenApiImportException("The document is larger than 5 MB.");

        JsonNode root;

        if (!document.TrimStart().StartsWith('{'))
            root = OpenApiYaml.Parse(document, MaxDepth);
        else
        {
            try
            {
                root = JsonNode.Parse(document, documentOptions: new JsonDocumentOptions { MaxDepth = MaxDepth, AllowDuplicateProperties = false });
            }
            catch (JsonException ex)
            {
                throw new OpenApiImportException(ex.Message.Contains("depth", StringComparison.OrdinalIgnoreCase)
                    ? $"The document is nested deeper than {MaxDepth} levels."
                    : "The document is not valid JSON.");
            }
        }

        if (root is not JsonObject obj || obj["openapi"] is not JsonValue version || !version.TryGetValue<string>(out var text) || !text.StartsWith("3.", StringComparison.Ordinal))
            throw new OpenApiImportException("The document is not an OpenAPI 3 document.");

        return new OpenApiImporter(obj).Read(key, name);
    }

    private ConnectorDefinition Read(string key, string name)
    {
        var info = _document["info"] as JsonObject;
        var title = Text(info?["title"]);

        var connector = new ConnectorDefinition
        {
            Key = key,
            Name = Limit(string.IsNullOrWhiteSpace(name) ? title ?? key : name.Trim(), 200),
            Description = Limit(Text(info?["description"]), 500),
            Icon = "api",
            BaseUrl = ReadServer(),
            Auth = [new ConnectorAuth { Key = "none", Label = "None", Type = ConnectorAuthType.None }]
        };

        ReadSecuritySchemes(connector);

        var names = new HashSet<string>(StringComparer.Ordinal);

        foreach (var (path, item) in _document["paths"] as JsonObject ?? [])
        {
            if (Resolve(item) is not JsonObject pathItem)
                continue;

            foreach (var method in _methods)
            {
                if (Resolve(pathItem[method]) is not JsonObject operation)
                    continue;

                if (connector.Actions.Count == MaxOperations)
                    throw new OpenApiImportException($"The document has more than {MaxOperations} operations.");

                connector.Actions.Add(ReadOperation(path, method, pathItem, operation, names));
            }
        }

        if (connector.Actions.Count == 0)
            throw new OpenApiImportException("The document has no operations.");

        return connector;
    }

    private string ReadServer()
    {
        if ((_document["servers"] as JsonArray)?.FirstOrDefault() is not JsonObject server || Text(server["url"]) is not { } url)
            return null;

        // Variables take their defaults.
        foreach (var (variable, definition) in server["variables"] as JsonObject ?? [])
            url = url.Replace($"{{{variable}}}", Text(definition?["default"]) ?? string.Empty, StringComparison.Ordinal);

        url = url.TrimEnd('/');

        return ConnectorRequestBuilder.CheckBaseUrl(url) is null ? url : null;
    }

    private void ReadSecuritySchemes(ConnectorDefinition connector)
    {
        foreach (var (schemeName, node) in (_document["components"] as JsonObject)?["securitySchemes"] as JsonObject ?? [])
        {
            if (Resolve(node) is not JsonObject scheme || connector.Auth.Count > 20)
                continue;

            var key = SafeName(schemeName);
            var type = Text(scheme["type"]);
            var httpScheme = Text(scheme["scheme"])?.ToLowerInvariant();
            var label = Limit(Text(scheme["description"]) ?? schemeName, 200);

            ConnectorAuth auth = (type, httpScheme) switch
            {
                ("http", "basic") => new() { Type = ConnectorAuthType.Basic, Credential = "${setting.userName}", Secret = "${secret.password}", Secrets = [new() { Name = "password", Label = "Password", Required = true }] },
                ("http", _) or ("oauth2", _) or ("openIdConnect", _) => new() { Type = ConnectorAuthType.Bearer, Credential = "${secret.token}", Secrets = [new() { Name = "token", Label = "Token", Required = true }] },
                ("apiKey", _) => ApiKey(scheme),
                _ => null
            };

            if (auth is null || connector.Auth.Exists(a => a.Key == key))
                continue;

            auth.Key = key;
            auth.Label = label;

            connector.Auth.Add(auth);

            if (auth.Type == ConnectorAuthType.Basic && !connector.Settings.Exists(s => s.Name == "userName"))
                connector.Settings.Add(new ConnectorField { Name = "userName", Label = "User name" });
        }
    }

    private static ConnectorAuth ApiKey(JsonObject scheme)
    {
        var name = Text(scheme["name"]);
        var location = Text(scheme["in"]) switch { "header" => "Header", "query" => "Query", "cookie" => "Cookie", _ => null };

        // A key that would have to go into a header HTTP owns cannot be sent.
        if (name is null || location is null || name.Length > 100 || name.Any(c => c is < '!' or > '~') || (location == "Header" && !ConnectorRequestBuilder.IsHeaderAllowed(name)))
            return null;

        return new ConnectorAuth { Type = ConnectorAuthType.ApiKey, KeyName = name, KeyLocation = location, Credential = "${secret.key}", Secrets = [new() { Name = "key", Label = "API key", Required = true }] };
    }

    private ConnectorAction ReadOperation(string path, string method, JsonObject pathItem, JsonObject operation, HashSet<string> names)
    {
        if (!path.StartsWith('/') || path.Length > 1000 || path.Any(char.IsControl) || path.Contains("${", StringComparison.Ordinal) || path.Contains("{{", StringComparison.Ordinal)
            || path.Split('/').Any(segment => Uri.UnescapeDataString(segment) is "." or ".."))
            throw new OpenApiImportException($"The path '{Limit(path, 100)}' is not valid.");

        var action = new ConnectorAction
        {
            Name = UniqueName(Text(operation["operationId"]) ?? $"{method}{path}", names),
            Title = Limit(Text(operation["summary"]) ?? $"{method.ToUpperInvariant()} {path}", 200),
            Description = Limit(Text(operation["description"]), 1000),
            Request = new ConnectorRequest { Method = method.ToUpperInvariant() },
            Retry = method == "get" ? new ConnectorRetry { MaxRetries = 3, StatusCodes = [408, 429, 500, 502, 503, 504], OnConnectionError = true } : new ConnectorRetry { MaxRetries = 3 }
        };

        var properties = new JsonObject();
        var required = new JsonArray();
        var inputNames = new HashSet<string>(StringComparer.Ordinal);
        var pathTemplate = path;

        foreach (var parameter in Parameters(pathItem, operation))
        {
            var parameterName = Text(parameter["name"]);
            var location = Text(parameter["in"]);

            if (parameterName is null || location is null)
                continue;

            // Headers that HTTP or the authentication own are left out.
            if (location == "header" && !ConnectorRequestBuilder.IsHeaderAllowed(parameterName))
                continue;

            if (location is "query" or "header" && (parameterName.Length > 100 || parameterName.Any(c => c is < '!' or > '~')))
                continue;

            if (location == "cookie")
                continue;

            var inputName = UniqueName(parameterName, inputNames);
            var placeholder = $"${{input.{inputName}}}";

            switch (location)
            {
                case "path":
                    pathTemplate = pathTemplate.Replace($"{{{parameterName}}}", placeholder, StringComparison.Ordinal);
                    break;
                case "query":
                    action.Request.Query[parameterName] = placeholder;
                    break;
                case "header":
                    action.Request.Headers[parameterName] = placeholder;
                    break;
            }

            properties[inputName] = Describe(Inline(parameter["schema"]) ?? new JsonObject(), Text(parameter["description"]));

            if (location == "path" || parameter["required"] is JsonValue isRequired && isRequired.TryGetValue<bool>(out var value) && value)
                required.Add(inputName);
        }

        // A path parameter the operation does not describe.
        if (PathParameterPattern().IsMatch(pathTemplate.Replace("${input.", "$input.", StringComparison.Ordinal)))
            throw new OpenApiImportException($"The path '{Limit(path, 100)}' has a parameter that is not described.");

        action.Request.Path = pathTemplate;

        if (Resolve(operation["requestBody"]) is JsonObject body && ReadBody(body) is { } content)
        {
            var bodyName = UniqueName("body", inputNames);

            action.Request.BodyType = content.Type;
            action.Request.Body = JsonValue.Create($"${{input.{bodyName}}}");
            properties[bodyName] = Describe(content.Schema, Text(body["description"]));

            if (body["required"] is JsonValue isRequired && isRequired.TryGetValue<bool>(out var value) && value)
                required.Add(bodyName);
        }

        action.InputSchema = new JsonObject { ["type"] = "object", ["required"] = required, ["properties"] = properties };
        action.OutputSchema = ReadOutput(operation);

        return action;
    }

    private IEnumerable<JsonObject> Parameters(JsonObject pathItem, JsonObject operation)
    {
        var parameters = new Dictionary<(string, string), JsonObject>();

        foreach (var node in (pathItem["parameters"] as JsonArray ?? []).Concat(operation["parameters"] as JsonArray ?? []))
        {
            // The operation's own description of a parameter replaces that of the path.
            if (Resolve(node) is JsonObject parameter && Text(parameter["name"]) is { } name)
                parameters[(name, Text(parameter["in"]))] = parameter;
        }

        return parameters.Values;
    }

    private (ConnectorBodyType Type, JsonObject Schema)? ReadBody(JsonObject body)
    {
        var content = body["content"] as JsonObject ?? [];

        foreach (var (mediaType, media) in content)
        {
            var type = mediaType.Split(';')[0].Trim().ToLowerInvariant();

            if (type == "application/json" || type.EndsWith("+json", StringComparison.Ordinal))
                return (ConnectorBodyType.Json, Inline(media?["schema"]) ?? []);

            if (type == "application/x-www-form-urlencoded")
                return (ConnectorBodyType.Form, Inline(media?["schema"]) ?? new JsonObject { ["type"] = "object" });
        }

        return null;
    }

    private JsonObject ReadOutput(JsonObject operation)
    {
        foreach (var status in new[] { "200", "201", "2XX", "default" })
        {
            if (Resolve((operation["responses"] as JsonObject)?[status]) is JsonObject response
                && (response["content"] as JsonObject)?.FirstOrDefault(c => c.Key.StartsWith("application/json", StringComparison.OrdinalIgnoreCase)).Value is JsonObject media)
            {
                return Inline(media["schema"]);
            }
        }

        return null;
    }

    private static JsonObject Describe(JsonObject schema, string description)
    {
        if (description is not null && schema["description"] is null)
            schema["description"] = Limit(description, 500);

        return schema;
    }

    /// <summary>
    /// Follows a <c>$ref</c> at the top of an object, such as that of a parameter.
    /// </summary>
    private JsonNode Resolve(JsonNode node)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);

        while (node is JsonObject obj && Text(obj["$ref"]) is { } reference)
        {
            if (!seen.Add(reference))
                throw new OpenApiImportException($"The reference '{Limit(reference, 100)}' points to itself.");

            node = Follow(reference);
        }

        return node;
    }

    /// <summary>
    /// A copy of a schema with every <c>$ref</c> replaced by what it points to.
    /// </summary>
    private JsonObject Inline(JsonNode schema) => Inline(schema, [], 0) as JsonObject;

    private JsonNode Inline(JsonNode node, HashSet<string> active, int depth)
    {
        if (depth > MaxDepth)
            throw new OpenApiImportException($"A schema is nested deeper than {MaxDepth} levels once its references are followed.");

        if (++_nodes > MaxSchemaNodes)
            throw new OpenApiImportException($"The schemas have more than {MaxSchemaNodes} parts once their references are followed.");

        switch (node)
        {
            case JsonObject obj when Text(obj["$ref"]) is { } reference:
                // A schema that contains itself stays open below that point.
                if (!active.Add(reference))
                    return new JsonObject();

                var inlined = Inline(Follow(reference), active, depth + 1);

                active.Remove(reference);

                return inlined;

            case JsonObject obj:
                var copy = new JsonObject();

                foreach (var (name, value) in obj)
                    copy[name] = Inline(value, active, depth + 1);

                return copy;

            case JsonArray array:
                return new JsonArray([.. array.Select(item => Inline(item, active, depth + 1))]);

            default:
                return node?.DeepClone();
        }
    }

    private JsonNode Follow(string reference)
    {
        if (++_references > MaxReferences)
            throw new OpenApiImportException($"The document follows more than {MaxReferences} references.");

        if (!reference.StartsWith("#/", StringComparison.Ordinal))
            throw new OpenApiImportException($"The reference '{Limit(reference, 100)}' points outside the document. Only references within it are followed.");

        JsonNode node = _document;

        foreach (var part in reference[2..].Split('/'))
        {
            var name = Uri.UnescapeDataString(part).Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);

            node = node switch
            {
                JsonObject obj when obj.TryGetPropertyValue(name, out var child) => child,
                JsonArray array when int.TryParse(name, out var index) && index >= 0 && index < array.Count => array[index],
                _ => throw new OpenApiImportException($"The reference '{Limit(reference, 100)}' points to nothing.")
            };
        }

        return node;
    }

    private static string UniqueName(string text, HashSet<string> taken)
    {
        var name = SafeName(text);

        if (name.Length > 90)
            name = name[..90];

        var candidate = name;

        for (var i = 2; !taken.Add(candidate); i++)
            candidate = $"{name}_{i}";

        return candidate;
    }

    private static string SafeName(string text)
    {
        var name = UnsafeNameCharacters().Replace(text ?? string.Empty, "_").Trim('_');

        return name.Length == 0 ? "x" : name;
    }

    private static string Text(JsonNode node) => node is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text.Trim() : null;

    private static string Limit(string text, int length) => text is null || text.Length <= length ? text : text[..length];
}
