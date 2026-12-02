using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Milvaion.Application.Features.Setup;

/// <summary>
/// Returns whether the first-run setup is open.
/// </summary>
public record GetSetupStatusQuery : IQuery<bool>;

/// <summary>
/// Handles the query.
/// </summary>
public class GetSetupStatusQueryHandler(ISetupService setupService) : IInterceptable, IQueryHandler<GetSetupStatusQuery, bool>
{
    /// <inheritdoc/>
    public async Task<Response<bool>> Handle(GetSetupStatusQuery request, CancellationToken cancellationToken)
        => Response<bool>.Success(await setupService.IsRequiredAsync(cancellationToken));
}
