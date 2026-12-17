using Fulow.Application.Interfaces;
using Milvasoft.DataAccess.EfCore.Bulk;

namespace Fulow.Infrastructure.Persistence.Context;

/// <summary>
/// Fulow scoped factory.
/// </summary>
/// <remarks>
/// Initializes new instance of <see cref="FulowDbContextScopedFactory"/>.
/// </remarks>
/// <param name="context"></param>
public class FulowDbContextAccessor(FulowDbContext context) : IFulowDbContextAccessor
{

    /// <summary>
    /// Db context creation implementation.
    /// </summary>
    /// <returns></returns>
    public IMilvaBulkDbContextBase GetDbContext() => context;
}
