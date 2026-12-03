using Microsoft.AspNetCore.Http;

namespace Milvaion.Application.Features.Ai.Connections;

/// <summary>
/// Who may decide which secret a connection uses and where it is sent.
/// </summary>
/// <remarks>
/// A connection sends a project secret to its provider or base URL, so choosing either is as powerful as managing the
/// secret itself.
/// </remarks>
public static class AiConnectionSecretAccess
{
    /// <summary>
    /// Permission needed besides the connection permission.
    /// </summary>
    public const string RequiredPermission = PermissionCatalog.SecretManagement.Update;

    /// <summary>
    /// Error that names the missing permission.
    /// </summary>
    public const string MissingPermissionMessage = $"The '{RequiredPermission}' permission is required to create an AI connection or to change its provider, base URL or secret.";

    /// <summary>
    /// Whether the caller holds the permission in the project of the request. False outside a request.
    /// </summary>
    public static bool CanChooseSecretTarget(this IHttpContextAccessor httpContextAccessor) => httpContextAccessor.CallerHolds(RequiredPermission);

    /// <summary>
    /// Error when someone else than an administrator lets a connection use a private address.
    /// </summary>
    public const string PrivateAddressMessage = "Only an administrator can let an AI connection use a private address.";

    /// <summary>
    /// Whether the caller may let a connection reach the server's network: a super admin.
    /// </summary>
    public static bool CanAllowPrivateAddress(this IHttpContextAccessor httpContextAccessor) => httpContextAccessor.CallerHolds(PermissionCatalog.App.SuperAdmin);

    /// <summary>
    /// Whether the caller holds <paramref name="permission"/>, or is a super admin. False outside a request.
    /// </summary>
    internal static bool CallerHolds(this IHttpContextAccessor httpContextAccessor, string permission)
    {
        var user = httpContextAccessor.HttpContext?.User;

        return user?.Identity?.IsAuthenticated == true && (user.IsInRole(PermissionCatalog.App.SuperAdmin) || user.IsInRole(permission));
    }
}
