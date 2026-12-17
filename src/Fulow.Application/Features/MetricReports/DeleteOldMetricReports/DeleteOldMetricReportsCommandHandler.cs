using Microsoft.EntityFrameworkCore;
using Milvasoft.Components.CQRS.Command;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Fulow.Application.Features.MetricReports.DeleteOldMetricReports;

/// <summary>
/// Deletes old metric reports that are older than a specified number of days.
/// </summary>
/// <param name="fulowDbContextAccessor"></param>
public class DeleteOldMetricReportsCommandHandler(IFulowDbContextAccessor fulowDbContextAccessor) : IInterceptable, ICommandHandler<DeleteOldMetricReportsCommand, int>
{
    private readonly IFulowDbContextAccessor _fulowDbContextAccessor = fulowDbContextAccessor;

    /// <inheritdoc />
    public async Task<Response<int>> Handle(DeleteOldMetricReportsCommand request, CancellationToken cancellationToken)
    {
        var cutoffDate = DateTime.UtcNow.AddDays(-request.OlderThanDays);

        var deletedCount = await _fulowDbContextAccessor.GetDbContext()
                                                           .Set<MetricReport>()
                                                           .Where(r => r.GeneratedAt < cutoffDate)
                                                           .ExecuteDeleteAsync(cancellationToken);

        return Response<int>.Success(deletedCount);
    }
}
