using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Interfaces;

/// <summary>
/// Permission manager for managing system permissions.
/// </summary>
public interface IPermissionManager : IInterceptable
{
    /// <summary>
    /// Get all permissions as entity.
    /// </summary>
    /// <returns></returns>
    Task<List<Permission>> GetAllPermissionsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Migrate permissions to the database.
    /// </summary>
    /// <param name="cancellationToken"></param>
    /// <param name="removeObsolete">
    /// When false, only permissions missing from the database are added and nothing is removed. Startup uses this, so an older
    /// instance still running during a rolling deploy cannot delete permissions (and their role assignments) a newer one added.
    /// </param>
    /// <returns></returns>
    Task<Response<string>> MigratePermissionsAsync(CancellationToken cancellationToken, bool removeObsolete = true);
}
