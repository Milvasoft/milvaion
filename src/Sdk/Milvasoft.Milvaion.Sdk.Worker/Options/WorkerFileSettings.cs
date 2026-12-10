namespace Milvasoft.Milvaion.Sdk.Worker.Options;

/// <summary>
/// Access to Milvaion files from jobs (<c>Worker:Files</c>). Workers on the Http or Grpc transport need nothing here:
/// they use the API address and key of the transport.
/// </summary>
public class WorkerFileSettings
{
    /// <summary>
    /// Address of the API, including its base path if it has one, such as <c>https://milvaion.example.com</c>. Defaults to
    /// <c>Worker:Http:BaseUrl</c> or <c>Worker:Grpc:Endpoint</c>.
    /// </summary>
    public string ApiBaseUrl { get; set; }

    /// <summary>
    /// API key with the <c>WorkerGateway.Connect</c> permission. Defaults to the key of the Http or Grpc transport.
    /// </summary>
    public string ApiKey { get; set; }

    /// <summary>
    /// Timeout of a request to the API, in seconds (default: 30). Transfers to and from storage have no timeout of
    /// their own; they stop with the job.
    /// </summary>
    public int RequestTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// The address and key in use: these settings, or those of the Http or Grpc transport. Nulls when there are none.
    /// </summary>
    internal (string BaseUrl, string ApiKey) Resolve(WorkerOptions options)
    {
        var baseUrl = FirstNonEmpty(ApiBaseUrl, options?.UsesHttp == true ? options.Http?.BaseUrl : null, options?.UsesGrpc == true ? options.Grpc?.Endpoint : null,
                                    options?.Http?.BaseUrl, options?.Grpc?.Endpoint);
        var apiKey = FirstNonEmpty(ApiKey, options?.Http?.ApiKey, options?.Grpc?.ApiKey);

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrWhiteSpace(apiKey))
            return (null, null);

        return (baseUrl.TrimEnd('/'), apiKey);
    }

    private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v));
}
