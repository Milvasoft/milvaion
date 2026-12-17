using Microsoft.EntityFrameworkCore;
using Fulow.Application.Interfaces;
using Milvasoft.DataAccess.EfCore.Configuration;

namespace Fulow.Infrastructure.Persistence.Context;

/// <summary>
/// Fulow scoped factory.
/// </summary>
/// <remarks>
/// Initializes new instance of <see cref="FulowDbContextScopedFactory"/>.
/// </remarks>
/// <param name="pooledFactory"></param>
/// <param name="dataAccessConfiguration"></param>
/// <param name="serviceProvider"></param>
public class FulowDbContextScopedFactory(IDbContextFactory<FulowDbContext> pooledFactory,
                                           IDataAccessConfiguration dataAccessConfiguration,
                                           IServiceProvider serviceProvider) : IDbContextFactory<FulowDbContext>
{

    /// <summary>
    /// Db context creation implementation.
    /// </summary>
    /// <returns></returns>
    public FulowDbContext CreateDbContext()
    {
        var context = pooledFactory.CreateDbContext();

        context.ServiceProvider = serviceProvider;
        context.SetDataAccessConfiguration(dataAccessConfiguration);
        context.ProjectContext = serviceProvider.GetService(typeof(IProjectContext)) as IProjectContext;

        return context;
    }
}
