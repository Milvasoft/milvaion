using Microsoft.EntityFrameworkCore;
using Fulow.Application.Dtos.MetricReportDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;

namespace Fulow.Application.Features.MetricReports.GetLatestMetricReport;

/// <summary>
/// Gets latest metric report for a specified metric type.
/// </summary>
/// <param name="fulowDbContextAccessor"></param>
public class GetLatestMetricReportQueryHandler(IFulowDbContextAccessor fulowDbContextAccessor) : IInterceptable, IQueryHandler<GetLatestMetricReportQuery, MetricReportDetailDto>
{
    private readonly IFulowDbContextAccessor _fulowDbContextAccessor = fulowDbContextAccessor;

    /// <inheritdoc />
    public async Task<Response<MetricReportDetailDto>> Handle(GetLatestMetricReportQuery request, CancellationToken cancellationToken)
    {
        // Reports carry a large payload, so only the newest one may be read.
        var report = await _fulowDbContextAccessor.GetDbContext()
                                                     .Set<MetricReport>()
                                                     .AsNoTracking()
                                                     .Where(r => r.MetricType == request.MetricType)
                                                     .OrderByDescending(r => r.GeneratedAt)
                                                     .Select(MetricReportDetailDto.Projection)
                                                     .FirstOrDefaultAsync(cancellationToken);

        if (report == null)
            return Response<MetricReportDetailDto>.Error(default, "Metric report not found for the specified type");

        return Response<MetricReportDetailDto>.Success(report);
    }
}
