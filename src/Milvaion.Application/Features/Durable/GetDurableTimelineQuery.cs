using Milvaion.Application.Execution;
using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Core.Abstractions;
using Milvasoft.Interception.Interceptors.Logging;

namespace Milvaion.Application.Features.Durable;

/// <summary>
/// The durable timeline of an occurrence: the checkpoints its code recorded and what it waits for.
/// </summary>
public record GetDurableTimelineQuery : IQuery<DurableTimelineDto>
{
    /// <summary>
    /// The occurrence.
    /// </summary>
    public Guid OccurrenceId { get; set; }
}

[Log]
public record GetDurableTimelineQueryHandler(IMilvaionRepositoryBase<JobOccurrence> OccurrenceRepository, IDurableExecution Durable) : IInterceptable, IQueryHandler<GetDurableTimelineQuery, DurableTimelineDto>
{
    public async Task<Response<DurableTimelineDto>> Handle(GetDurableTimelineQuery request, CancellationToken cancellationToken)
    {
        // The repository keeps to the project of the request.
        var occurrence = await OccurrenceRepository.GetFirstOrDefaultAsync(o => o.Id == request.OccurrenceId, projection: o => new JobOccurrence { Id = o.Id }, cancellationToken: cancellationToken);

        if (occurrence == null)
            return Response<DurableTimelineDto>.Error(null, "Occurrence not found");

        var timeline = await Durable.GetTimelineAsync(request.OccurrenceId, cancellationToken);

        if (timeline != null)
        {
            // Results can be large; the page shows the start of each.
            foreach (var checkpoint in timeline.Checkpoints.Where(c => c.Result?.Length > MaxShownResult))
                checkpoint.Result = checkpoint.Result[..MaxShownResult] + "…";
        }

        return Response<DurableTimelineDto>.Success(timeline);
    }

    private const int MaxShownResult = 4000;
}
