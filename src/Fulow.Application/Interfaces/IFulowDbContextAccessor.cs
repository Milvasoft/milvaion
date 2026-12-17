using Milvasoft.DataAccess.EfCore.Bulk;

namespace Fulow.Application.Interfaces;

/// <summary>
/// Interface for FulowDbContextAccessor.
/// </summary>
public interface IFulowDbContextAccessor
{
    /// <summary>
    /// Get db context.
    /// </summary>
    /// <returns></returns>
    IMilvaBulkDbContextBase GetDbContext();
}