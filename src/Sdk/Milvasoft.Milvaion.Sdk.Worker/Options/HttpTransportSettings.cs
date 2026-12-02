namespace Milvasoft.Milvaion.Sdk.Worker.Options;

/// <summary>
/// Connection to the API's worker gateway (<c>Worker:Http</c>), used when the transport is Http.
/// </summary>
public class HttpTransportSettings
{
    /// <summary>
    /// Base address of the API, including its base path if it has one. Example: <c>https://milvaion.example.com</c>.
    /// </summary>
    public string BaseUrl { get; set; }

    /// <summary>
    /// API key with the <c>WorkerGateway.Connect</c> permission.
    /// </summary>
    public string ApiKey { get; set; }

    /// <summary>
    /// Timeout of one request in seconds, on top of the time a long poll waits (default: 30).
    /// </summary>
    public int RequestTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// How long a request for jobs waits for one, in seconds (default: 20, at most 30).
    /// </summary>
    public int LeaseWaitSeconds { get; set; } = 20;

    /// <summary>
    /// The settings when they are usable, an error otherwise.
    /// </summary>
    internal HttpTransportSettings Validate()
    {
        if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidOperationException("Worker:Http:BaseUrl must be the http(s) address of the Milvaion API.");

        if (string.IsNullOrWhiteSpace(ApiKey))
            throw new InvalidOperationException("Worker:Http:ApiKey is required.");

        return this;
    }
}
