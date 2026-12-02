namespace Milvaion.Application.Interfaces;

/// <summary>
/// Downloads an OpenAPI document to import.
/// </summary>
public interface IConnectorDocumentFetcher
{
    /// <summary>
    /// The document at <paramref name="url"/>. Only public addresses are contacted, redirects are not followed and the
    /// answer is limited in size and time.
    /// </summary>
    /// <exception cref="Connectors.OpenApiImportException">The document could not be downloaded. The message says why.</exception>
    Task<string> FetchAsync(string url, CancellationToken cancellationToken = default);
}
