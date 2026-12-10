namespace Milvasoft.Milvaion.Sdk.Worker.Options;

/// <summary>
/// Connection to the API's gRPC worker gateway (<c>Worker:Grpc</c>), used when the transport is Grpc: one HTTP/2 stream
/// to the API, normally over HTTPS on port 443.
/// </summary>
public class GrpcTransportSettings
{
    /// <summary>
    /// Address of the API, including its base path if it has one. Example: <c>https://milvaion.example.com</c>.
    /// </summary>
    public string Endpoint { get; set; }

    /// <summary>
    /// API key with the <c>WorkerGateway.Connect</c> permission, sent as X-ApiKey metadata.
    /// </summary>
    public string ApiKey { get; set; }

    /// <summary>
    /// Allows an <c>http://</c> endpoint (HTTP/2 without TLS, "h2c"). For local development only: the API key would travel
    /// in clear text. The API must listen with HTTP/2 only on that port. Default: false.
    /// </summary>
    public bool AllowInsecure { get; set; }

    /// <summary>
    /// Accepts any server certificate. For local development with a self-signed certificate only. Default: false.
    /// </summary>
    public bool AcceptAnyServerCertificate { get; set; }

    /// <summary>
    /// Interval of HTTP/2 keepalive pings while the stream is idle, in seconds. Keeps proxies and load balancers from
    /// closing an idle stream and finds a dead connection. 0 disables them. Default: 30.
    /// </summary>
    public int KeepAlivePingSeconds { get; set; } = 30;

    /// <summary>
    /// How long a keepalive ping may go unanswered before the connection is considered dead, in seconds. Default: 20.
    /// </summary>
    public int KeepAlivePingTimeoutSeconds { get; set; } = 20;

    /// <summary>
    /// Largest message received or sent, in bytes. Must not be above the API's <c>WorkerGateway:Grpc:MaxMessageBytes</c>.
    /// Default: 16 MiB.
    /// </summary>
    public int MaxMessageBytes { get; set; } = 16 * 1024 * 1024;

    /// <summary>
    /// How long a request on the stream (a settlement, a status batch) may wait for its answer, including the wait for a
    /// connection, in seconds. Default: 30.
    /// </summary>
    public int RequestTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// Ceiling of the first reconnection delay, in milliseconds. Delays double up to <see cref="ReconnectMaxDelaySeconds"/>,
    /// with full jitter. Default: 500.
    /// </summary>
    public int ReconnectInitialDelayMs { get; set; } = 500;

    /// <summary>
    /// Ceiling of every reconnection delay, in seconds. Default: 30.
    /// </summary>
    public int ReconnectMaxDelaySeconds { get; set; } = 30;

    /// <summary>
    /// Falls back to the HTTP worker gateway (long polls on the same API) when the endpoint does not speak gRPC, for
    /// example behind a proxy without HTTP/2 to the API or with the gRPC gateway disabled. Decided once, from the first
    /// connection attempts; the worker uses HTTP until it restarts. Default: false.
    /// </summary>
    public bool FallbackToHttp { get; set; }

    /// <summary>
    /// Base address of the HTTP gateway for the fallback. Default: <see cref="Endpoint"/>.
    /// </summary>
    public string FallbackBaseUrl { get; set; }

    /// <summary>
    /// Failed attempts of the kind "this is not a gRPC endpoint" (UNIMPLEMENTED, an HTTP/1.1-only answer, a non-gRPC
    /// response) before the worker falls back to HTTP. Network errors do not count. Default: 3.
    /// </summary>
    public int FallbackAfterAttempts { get; set; } = 3;

    /// <summary>
    /// The settings when they are usable, an error otherwise.
    /// </summary>
    internal GrpcTransportSettings Validate()
    {
        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("Worker:Grpc:Endpoint must be the http(s) address of the Milvaion API.");

        if (uri.Scheme == Uri.UriSchemeHttp && !AllowInsecure)
            throw new InvalidOperationException("Worker:Grpc:Endpoint is http://, which sends the API key in clear text. Use https://, or set Worker:Grpc:AllowInsecure=true for local development.");

        if (string.IsNullOrWhiteSpace(ApiKey))
            throw new InvalidOperationException("Worker:Grpc:ApiKey is required.");

        if (FallbackToHttp && !string.IsNullOrWhiteSpace(FallbackBaseUrl)
            && (!Uri.TryCreate(FallbackBaseUrl, UriKind.Absolute, out var fallback) || (fallback.Scheme != Uri.UriSchemeHttp && fallback.Scheme != Uri.UriSchemeHttps)))
        {
            throw new InvalidOperationException("Worker:Grpc:FallbackBaseUrl must be the http(s) address of the Milvaion API.");
        }

        return this;
    }
}
