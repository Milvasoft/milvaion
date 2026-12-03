namespace Milvaion.Application.Interfaces;

/// <summary>
/// First-run setup: sets the password of the first administrator for whoever has the token that was printed to the console.
/// </summary>
public interface ISetupService
{
    /// <summary>
    /// Whether setup is open: there is no administrator and a token was issued.
    /// </summary>
    Task<bool> IsRequiredAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Issues a token and prints it to the console, once. Does nothing when there is an administrator.
    /// </summary>
    Task AnnounceAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Issues a new token, which replaces an earlier one. Only its hash is stored.
    /// </summary>
    /// <returns>The token, or null when there is an administrator.</returns>
    Task<string> IssueTokenAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Sets the password of the first administrator and uses up the token.
    /// </summary>
    /// <returns>False when the token is wrong or used, or there is an administrator.</returns>
    Task<bool> CompleteAsync(string token, string password, CancellationToken cancellationToken = default);
}
