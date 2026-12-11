using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Milvaion.Application.Audit;

/// <summary>
/// Builds the details of an audit row: the request with its secrets masked, and the reason of a refusal or failure.
/// </summary>
/// <remarks>
/// A property is masked by its name, at any depth: passwords, secrets, tokens, keys, credentials, connection strings,
/// webhook addresses (they carry their own token) and the like. Commands that carry secrets in properties with other names
/// do not record their request at all (<see cref="UserActivityTrackAttribute.RecordRequest"/>).
/// </remarks>
public static class AuditDetails
{
    /// <summary>The most a details document may take, in UTF-8 bytes.</summary>
    public const int MaxBytes = 8 * 1024;

    /// <summary>What a masked value is replaced with.</summary>
    public const string Mask = "***";

    private const int _maxString = 500;
    private const int _maxItems = 50;
    private const int _maxDepth = 8;

    private static readonly string[] _secretFragments =
    [
        "password", "passwd", "passphrase", "secret", "token", "credential", "connectionstring", "privatekey", "apikey",
        "accesskey", "secretkey", "signingkey", "encryptionkey", "masterkey", "sharedkey", "hmackey", "webhookurl",
        "authorization", "cookie", "encryptedsettings", "encryptedvalue", "pfx", "certificate", "otp", "recoverycode"
    ];

    private static readonly JsonSerializerOptions _options = new()
    {
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
        MaxDepth = 32,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals
    };

    /// <summary>
    /// True when a property of this name holds a secret.
    /// </summary>
    public static bool IsSecretName(string name)
    {
        if (string.IsNullOrEmpty(name))
            return false;

        var normalized = name.Replace("_", string.Empty).Replace("-", string.Empty).ToLowerInvariant();

        return Array.Exists(_secretFragments, normalized.Contains);
    }

    /// <summary>
    /// The details document for a request and a reason, or null when there is neither.
    /// </summary>
    public static string Build(object request, string reason)
    {
        var details = new JsonObject();

        if (!string.IsNullOrWhiteSpace(reason))
            details["reason"] = Truncate(reason.Trim(), _maxString);

        var masked = MaskRequest(request);

        if (masked is not null)
            details["request"] = masked;

        if (details.Count == 0)
            return null;

        var json = details.ToJsonString();

        if (Encoding.UTF8.GetByteCount(json) <= MaxBytes)
            return json;

        // Too large: keep the reason and say how large the request was.
        details["request"] = new JsonObject { ["truncated"] = true, ["bytes"] = Encoding.UTF8.GetByteCount(masked?.ToJsonString() ?? string.Empty) };

        return details.ToJsonString();
    }

    /// <summary>
    /// The request as JSON with its secrets masked, long strings cut and long lists shortened. Null when there is no
    /// request or it cannot be written as JSON.
    /// </summary>
    public static JsonNode MaskRequest(object request)
    {
        if (request is null)
            return null;

        JsonNode node;

        try
        {
            node = JsonSerializer.SerializeToNode(request, request.GetType(), _options);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException or ArgumentException or ObjectDisposedException)
        {
            return null;
        }

        return Clean(node, 0);
    }

    private static JsonNode Clean(JsonNode node, int depth)
    {
        switch (node)
        {
            case null:
                return null;

            case JsonObject obj when depth >= _maxDepth:
                return JsonValue.Create($"{{{obj.Count} properties}}");

            case JsonObject obj:
                var cleaned = new JsonObject();

                foreach (var (name, value) in obj)
                {
                    if (IsSecretName(name))
                        cleaned[name] = value is null || (value is JsonValue v && v.TryGetValue<string>(out var s) && s.Length == 0) ? null : Mask;
                    else
                        cleaned[name] = Clean(value, depth + 1);
                }

                return cleaned;

            case JsonArray array:
                var list = new JsonArray();

                foreach (var item in array.Take(_maxItems))
                    list.Add(Clean(item, depth + 1));

                if (array.Count > _maxItems)
                    list.Add(JsonValue.Create($"... {array.Count - _maxItems} more"));

                return list;

            case JsonValue value when value.TryGetValue<string>(out var text):
                // JSON kept in a string (job data, payloads) is cleaned like the rest, so its secrets are masked too.
                if (ParseEmbedded(text) is { } embedded)
                    return Clean(embedded, depth + 1);

                return JsonValue.Create(Truncate(text, _maxString));

            default:
                return node.DeepClone();
        }
    }

    private static JsonNode ParseEmbedded(string text)
    {
        var trimmed = text.AsSpan().Trim();

        if (trimmed.Length < 2 || !((trimmed[0] == '{' && trimmed[^1] == '}') || (trimmed[0] == '[' && trimmed[^1] == ']')))
            return null;

        try
        {
            return JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : string.Concat(value.AsSpan(0, max), "…");
}
