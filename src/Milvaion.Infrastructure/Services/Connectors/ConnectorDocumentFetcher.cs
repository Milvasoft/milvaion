using Milvaion.Application.Connectors;
using Milvaion.Application.Interfaces;
using System.Net;
using System.Text;

namespace Milvaion.Infrastructure.Services.Connectors;

/// <summary>
/// Downloads OpenAPI documents through the outbound address guard, so the API cannot be made to read an internal address.
/// </summary>
public sealed class ConnectorDocumentFetcher(IHttpClientFactory httpClientFactory) : IConnectorDocumentFetcher
{
    /// <summary>
    /// Name of the HTTP client.
    /// </summary>
    public const string ClientName = "connector-documents";

    /// <inheritdoc/>
    public async Task<string> FetchAsync(string url, CancellationToken cancellationToken = default)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) || !string.IsNullOrEmpty(uri.UserInfo))
            throw new OpenApiImportException("The address must be an absolute http or https address without a user name.");

        HttpResponseMessage response;

        try
        {
            response = await httpClientFactory.CreateClient(ClientName).GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (HttpRequestException)
        {
            // The reason could tell an internal network apart from a closed port.
            throw new OpenApiImportException("The document could not be downloaded. Only public addresses can be read.");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new OpenApiImportException("The document could not be downloaded in time.");
        }

        using (response)
        {
            if (response.StatusCode != HttpStatusCode.OK)
                throw new OpenApiImportException($"The address answered {(int)response.StatusCode}. Redirects are not followed.");

            if (response.Content.Headers.ContentLength > OpenApiImporter.MaxDocumentBytes)
                throw new OpenApiImportException("The document is larger than 5 MB.");

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var buffer = new MemoryStream();

            var chunk = new byte[81920];
            int read;

            while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
            {
                if (buffer.Length + read > OpenApiImporter.MaxDocumentBytes)
                    throw new OpenApiImportException("The document is larger than 5 MB.");

                buffer.Write(chunk, 0, read);
            }

            return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
    }
}
