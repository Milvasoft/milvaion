using Microsoft.Extensions.DependencyInjection;

namespace Fulow.Infrastructure.LazyImpl;

/// <summary>
/// Custom <see cref="Lazy{T}"/> class.
/// </summary>
/// <typeparam name="T"></typeparam>
/// <remarks>
/// Constructor of <see cref="FulowLazy{T}"/>.
/// </remarks>
/// <param name="serviceProvider"></param>
public class FulowLazy<T>(IServiceProvider serviceProvider) : Lazy<T>(serviceProvider.GetRequiredService<T>)
{
}
