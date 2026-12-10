using Microsoft.EntityFrameworkCore;
using Milvaion.Application.Dtos.ScheduledJobDtos;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Core.Helpers;
using System.Linq.Expressions;

namespace Milvaion.Application.Features.ScheduledJobs.GetScheduledJobList;

/// <summary>
/// Handles the scheduledjob list operation.
/// </summary>
/// <param name="scheduledjobRepository"></param>
/// <param name="milvaionDbContextAccessor"></param>
public class GetScheduledJobListQueryHandler(IMilvaionRepositoryBase<ScheduledJob> scheduledjobRepository, IMilvaionDbContextAccessor milvaionDbContextAccessor) : IInterceptable, IListQueryHandler<GetScheduledJobListQuery, ScheduledJobListDto>
{
    private readonly IMilvaionRepositoryBase<ScheduledJob> _scheduledjobRepository = scheduledjobRepository;
    private readonly IMilvaionDbContextAccessor _milvaionDbContextAccessor = milvaionDbContextAccessor;

    /// <inheritdoc/>
    public async Task<ListResponse<ScheduledJobListDto>> Handle(GetScheduledJobListQuery request, CancellationToken cancellationToken)
    {
        Expression<Func<ScheduledJob, bool>> predicate = null;

        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {

            if (Guid.TryParse(request.SearchTerm, out var guid))
            {
                predicate = c => c.Id == guid;
            }
            else
            {
                foreach (var word in request.SearchTerm.Split((char[])null, StringSplitOptions.RemoveEmptyEntries))
                {
                    var pattern = word.ToContainsPattern();

                    predicate = And(predicate, c => EF.Functions.ILike(c.DisplayName, pattern, MilvaionExtensions.LikeEscapeCharacter) ||
                                                    EF.Functions.ILike(c.Description, pattern, MilvaionExtensions.LikeEscapeCharacter) ||
                                                    EF.Functions.ILike(c.Tags, pattern, MilvaionExtensions.LikeEscapeCharacter) ||
                                                    EF.Functions.ILike(c.JobNameInWorker, pattern, MilvaionExtensions.LikeEscapeCharacter) ||
                                                    EF.Functions.ILike(c.ExternalJobId, pattern, MilvaionExtensions.LikeEscapeCharacter));
                }
            }
        }

        // Jobs of inline workflow steps are listed only when asked for. An id finds any job.
        if (request.OwnerWorkflowId is Guid ownerWorkflowId)
            predicate = And(predicate, c => c.OwnerWorkflowId == ownerWorkflowId);
        else if (request.OwnedByWorkflow == true)
            predicate = And(predicate, c => c.OwnerWorkflowId != null);
        else if (!Guid.TryParse(request.SearchTerm, out _))
            predicate = And(predicate, c => c.OwnerWorkflowId == null);

        if (request.LastStatus is JobOccurrenceStatus lastStatus)
            predicate = And(predicate, c => c.Occurrences.OrderByDescending(o => o.CreatedAt).Select(o => (JobOccurrenceStatus?)o.Status).FirstOrDefault() == lastStatus);

        var response = await _scheduledjobRepository.GetAllAsync(request, condition: predicate, projection: ScheduledJobListDto.Projection, cancellationToken: cancellationToken);

        return response;
    }

    private static Expression<Func<ScheduledJob, bool>> And(Expression<Func<ScheduledJob, bool>> left, Expression<Func<ScheduledJob, bool>> right)
        => left == null ? right : left.Append(right, ExpressionType.AndAlso);
}
