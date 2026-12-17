using Fulow.Application.Dtos.DashboardDtos;
using Milvasoft.Components.CQRS.Query;

namespace Fulow.Application.Features.Dashboard.GetDashboard;

/// <summary>
/// Query for getting dashboard statistics.
/// </summary>
public record GetDashboardQuery : IQuery<DashboardDto>
{
}