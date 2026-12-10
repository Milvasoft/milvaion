namespace Milvasoft.Milvaion.Sdk.Worker.Options;

/// <summary>
/// Access to the project's key/value store from jobs (<c>Worker:Kv</c>), for <c>context.Kv</c>.
/// </summary>
public class WorkerKvSettings
{
    /// <summary>
    /// Address of the API, including its base path if it has one. Defaults to that of <c>Worker:Files</c>, then
    /// <c>Worker:Http:BaseUrl</c> or <c>Worker:Grpc:Endpoint</c>.
    /// </summary>
    public string ApiBaseUrl { get; set; }

    /// <summary>
    /// API key with the KvStoreManagement permissions of the project. Defaults to the key of <c>Worker:Files</c> or of the
    /// Http or Grpc transport.
    /// </summary>
    public string ApiKey { get; set; }

    /// <summary>
    /// Timeout of a request, in seconds (default: 30).
    /// </summary>
    public int RequestTimeoutSeconds { get; set; } = 30;

    internal (string BaseUrl, string ApiKey) Resolve(WorkerOptions options)
    {
        var fallback = (options?.Files ?? new WorkerFileSettings()).Resolve(options);
        var baseUrl = string.IsNullOrWhiteSpace(ApiBaseUrl) ? fallback.BaseUrl : ApiBaseUrl.Trim();
        var apiKey = string.IsNullOrWhiteSpace(ApiKey) ? fallback.ApiKey : ApiKey.Trim();

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrWhiteSpace(apiKey))
            return (null, null);

        return (baseUrl, apiKey);
    }
}
