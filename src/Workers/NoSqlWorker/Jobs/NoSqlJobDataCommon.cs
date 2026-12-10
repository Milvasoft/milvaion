using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NoSqlWorker.Jobs;

/// <summary>
/// Configuration keys of the connection aliases offered in job forms.
/// </summary>
public static class NoSqlConfigKeys
{
    /// <summary>MongoDB connection aliases.</summary>
    public const string MongoDb = "NoSqlWorker:MongoDb";

    /// <summary>Redis connection aliases.</summary>
    public const string Redis = "NoSqlWorker:Redis";

    /// <summary>Elasticsearch/OpenSearch connection aliases.</summary>
    public const string Search = "NoSqlWorker:Search";
}

/// <summary>
/// Credentials that replace those of the configured connection for one job. Use project secret references such as
/// {{secret:mongo-password}}, never literal values. The host always comes from the worker configuration.
/// </summary>
public class NoSqlCredentials
{
    /// <summary>
    /// User name (MongoDB, Redis ACL user, Elasticsearch basic auth).
    /// </summary>
    [Description("User name. Use a secret reference like {{secret:db-user}}")]
    public string Username { get; set; }

    /// <summary>
    /// Password (MongoDB, Redis, Elasticsearch basic auth).
    /// </summary>
    [Description("Password. Use a secret reference like {{secret:db-password}}")]
    public string Password { get; set; }

    /// <summary>
    /// Elasticsearch API key (base64 id:key).
    /// </summary>
    [Description("Elasticsearch/OpenSearch API key. Use a secret reference")]
    public string ApiKey { get; set; }

    /// <summary>
    /// Whether any field is set.
    /// </summary>
    public bool HasAny() => !string.IsNullOrWhiteSpace(Username) || !string.IsNullOrWhiteSpace(Password) || !string.IsNullOrWhiteSpace(ApiKey);
}

/// <summary>
/// Reads a JSON field written either as a string holding JSON or as JSON itself (object, array, number...), and keeps it as
/// JSON text. Job data can then carry <c>"filter": { "status": "A" }</c> as well as <c>"filter": "{ \"status\": \"A\" }"</c>.
/// </summary>
public sealed class RawJsonStringConverter : JsonConverter<string>
{
    /// <inheritdoc/>
    public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return null;

            case JsonTokenType.String:
                return reader.GetString();

            default:
                using (var document = JsonDocument.ParseValue(ref reader))
                    return document.RootElement.GetRawText();
        }
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}
