namespace Fulow.Application.Utils.Projects;

/// <summary>
/// Claim types Fulow adds to the principals it builds.
/// </summary>
public static class FulowClaimTypes
{
    /// <summary>
    /// Id of the Fulow user account. Set in local tokens and on OIDC principals after provisioning; a value the
    /// identity provider puts in its own token under this type is removed before Fulow's is added.
    /// </summary>
    public const string UserId = "fulow_uid";
}
