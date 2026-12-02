namespace Milvaion.Application.Interfaces;

/// <summary>
/// Checks that a provider can be reached and is configured correctly.
/// </summary>
public interface IIdentityProviderTester
{
    /// <summary>
    /// Tests <paramref name="provider"/>. Never throws for an unreachable or misconfigured provider, and never passes on
    /// what the other side answered.
    /// </summary>
    Task<IdentityProviderTestOutcome> TestAsync(ResolvedIdentityProvider provider, CancellationToken cancellationToken = default);
}

/// <summary>
/// Result of a provider test. Deliberately coarse: telling refused, timed out and not found apart would make the test a
/// way to scan the server's network.
/// </summary>
public enum IdentityProviderTestOutcome
{
    /// <summary>Everything that can be checked works.</summary>
    Success = 0,

    /// <summary>The provider did not give a usable answer in time.</summary>
    Unreachable = 1,

    /// <summary>The answer is not an OIDC discovery document, or lacks required fields.</summary>
    InvalidMetadata = 2,

    /// <summary>The discovery document names an issuer these settings do not accept.</summary>
    IssuerMismatch = 3,

    /// <summary>The signing keys could not be read.</summary>
    KeysUnavailable = 4,

    /// <summary>The directory refused the service account.</summary>
    BindRefused = 5,

    /// <summary>The directory answered, but the search base could not be read.</summary>
    SearchBaseUnavailable = 6,

    /// <summary>The directory answered. Without a service account nothing more can be checked.</summary>
    ReachableOnly = 7,

    /// <summary>The stored settings cannot be decrypted.</summary>
    SettingsUnreadable = 8
}
