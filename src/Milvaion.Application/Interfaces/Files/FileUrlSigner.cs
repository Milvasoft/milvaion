using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Milvaion.Application.Interfaces.Files;

/// <summary>
/// Signs and checks the API's own short-lived file URLs (<c>/api/v1/files/blob?token=...</c>), used when the store cannot
/// presign (Local) or clients must not reach it directly. The token carries the object key, the method it allows, its
/// expiry and, for downloads, the name to save as; an HMAC-SHA256 under <see cref="FileStoreOptions.SigningKey"/> keeps
/// it from being changed.
/// </summary>
public sealed class FileUrlSigner
{
    /// <summary>Path of the blob endpoint, relative to the API's address.</summary>
    public const string BlobPath = "api/v1/files/blob";

    private readonly byte[] _key;

    /// <summary>
    /// Uses <paramref name="signingKey"/>, or a random key when it is empty (one instance only).
    /// </summary>
    public FileUrlSigner(string signingKey)
    {
        if (string.IsNullOrEmpty(signingKey))
        {
            _key = RandomNumberGenerator.GetBytes(32);
            IsEphemeral = true;
        }
        else
        {
            if (signingKey.Length < 32)
                throw new InvalidOperationException("FileStore:SigningKey must have at least 32 characters.");

            _key = SHA256.HashData(Encoding.UTF8.GetBytes(signingKey));
        }
    }

    /// <summary>Whether the key was made at start, so URLs work only on this instance until it restarts.</summary>
    public bool IsEphemeral { get; }

    /// <summary>
    /// A relative URL that allows <paramref name="method"/> (GET or PUT) on <paramref name="key"/> until <paramref name="expiresAt"/>.
    /// </summary>
    public string CreateUrl(string method, string key, DateTime expiresAt, string contentType = null, string downloadName = null)
        => $"{BlobPath}?token={Uri.EscapeDataString(CreateToken(method, key, expiresAt, contentType, downloadName))}";

    /// <summary>
    /// The token of <see cref="CreateUrl"/>.
    /// </summary>
    public string CreateToken(string method, string key, DateTime expiresAt, string contentType = null, string downloadName = null)
    {
        var payload = new FileUrlClaims
        {
            Method = method.ToUpperInvariant(),
            Key = key,
            Expires = new DateTimeOffset(DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc)).ToUnixTimeSeconds(),
            ContentType = contentType,
            Name = downloadName
        };

        var body = JsonSerializer.SerializeToUtf8Bytes(payload);

        return $"{Base64Url(body)}.{Base64Url(HMACSHA256.HashData(_key, body))}";
    }

    /// <summary>
    /// The claims of a token when its signature is right, it allows <paramref name="method"/> and it has not expired;
    /// null otherwise.
    /// </summary>
    public FileUrlClaims Validate(string token, string method, DateTime now)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 8192)
            return null;

        var dot = token.IndexOf('.');

        if (dot <= 0 || dot == token.Length - 1)
            return null;

        byte[] body;
        byte[] signature;

        try
        {
            body = FromBase64Url(token[..dot]);
            signature = FromBase64Url(token[(dot + 1)..]);
        }
        catch (FormatException)
        {
            return null;
        }

        if (!CryptographicOperations.FixedTimeEquals(signature, HMACSHA256.HashData(_key, body)))
            return null;

        FileUrlClaims claims;

        try
        {
            claims = JsonSerializer.Deserialize<FileUrlClaims>(body);
        }
        catch (JsonException)
        {
            return null;
        }

        if (claims is null || string.IsNullOrEmpty(claims.Key) || !string.Equals(claims.Method, method, StringComparison.OrdinalIgnoreCase))
            return null;

        if (DateTimeOffset.FromUnixTimeSeconds(claims.Expires).UtcDateTime < DateTime.SpecifyKind(now, DateTimeKind.Utc))
            return null;

        return claims;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string value)
    {
        var base64 = value.Replace('-', '+').Replace('_', '/');

        base64 += (base64.Length % 4) switch { 2 => "==", 3 => "=", 0 => string.Empty, _ => throw new FormatException() };

        return Convert.FromBase64String(base64);
    }
}

/// <summary>
/// What a signed file URL allows.
/// </summary>
public sealed class FileUrlClaims
{
    /// <summary>GET or PUT.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("m")]
    public string Method { get; set; }

    /// <summary>Object key.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("k")]
    public string Key { get; set; }

    /// <summary>Expiry, Unix seconds.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("e")]
    public long Expires { get; set; }

    /// <summary>Content type to store (PUT) or send (GET).</summary>
    [System.Text.Json.Serialization.JsonPropertyName("c")]
    public string ContentType { get; set; }

    /// <summary>Name to save a download as.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("n")]
    public string Name { get; set; }
}
