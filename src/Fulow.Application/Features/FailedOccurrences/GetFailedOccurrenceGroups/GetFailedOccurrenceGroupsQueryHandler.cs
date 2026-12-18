using Milvasoft.Components.CQRS.Query;
using Milvasoft.Components.Rest.MilvaResponse;
using Milvasoft.Components.Rest.Request;
using Milvasoft.Components.Rest.Enums;
using Milvasoft.Core.Abstractions;
using System.Linq.Expressions;
using System.Text.RegularExpressions;

namespace Fulow.Application.Features.FailedOccurrences.GetFailedOccurrenceGroups;

/// <summary>
/// Handles the grouping of failures by their error.
/// </summary>
public partial class GetFailedOccurrenceGroupsQueryHandler(IFulowRepositoryBase<FailedOccurrence> failedOccurrenceRepository) : IInterceptable, IQueryHandler<GetFailedOccurrenceGroupsQuery, FailedOccurrenceGroupsDto>
{
    /// <summary>Failures read at most, newest first.</summary>
    public const int MaxRead = 2_000;

    /// <summary>Ids given at most, over all groups.</summary>
    public const int MaxIds = 300;

    private const int _maxGroups = 40;
    private const int _maxErrorLength = 300;

    /// <inheritdoc/>
    public async Task<Response<FailedOccurrenceGroupsDto>> Handle(GetFailedOccurrenceGroupsQuery request, CancellationToken cancellationToken)
    {
        Expression<Func<FailedOccurrence, bool>> condition = f => (request.JobId == null || f.JobId == request.JobId)
                                                                  && (request.Resolved == null || f.Resolved == request.Resolved)
                                                                  && (request.Since == null || f.FailedAt >= request.Since)
                                                                  && (request.Until == null || f.FailedAt <= request.Until);

        var list = new ListRequest { PageNumber = 1, RowCount = MaxRead, Sorting = new SortRequest { SortBy = nameof(FailedOccurrence.Id), Type = SortType.Desc } };

        var found = await failedOccurrenceRepository.GetAllAsync(list,
                                                                 condition: condition,
                                                                 projection: f => new FailedOccurrence
                                                                 {
                                                                     Id = f.Id,
                                                                     JobDisplayName = f.JobDisplayName,
                                                                     FailedAt = f.FailedAt,
                                                                     Exception = f.Exception == null ? null : f.Exception.Substring(0, 2_000)
                                                                 },
                                                                 cancellationToken: cancellationToken);

        var failures = found.Data ?? [];

        return Response<FailedOccurrenceGroupsDto>.Success(new FailedOccurrenceGroupsDto(found.TotalDataCount ?? failures.Count, failures.Count, Group(failures)));
    }

    /// <summary>
    /// The groups, largest first. Errors that differ only in an id, a time or another long number are the same error.
    /// </summary>
    public static List<FailedOccurrenceGroupDto> Group(IReadOnlyCollection<FailedOccurrence> failures)
    {
        var idsLeft = MaxIds;
        var groups = new List<FailedOccurrenceGroupDto>();

        foreach (var group in failures.GroupBy(f => Variable().Replace(FirstLine(f.Exception), "#")).OrderByDescending(g => g.Count()).Take(_maxGroups))
        {
            var newestFirst = group.OrderByDescending(f => f.FailedAt).ToList();
            var ids = newestFirst.Take(idsLeft).Select(f => f.Id).ToList();

            idsLeft -= ids.Count;

            groups.Add(new FailedOccurrenceGroupDto(newestFirst.Count,
                                                    FirstLine(newestFirst[0].Exception),
                                                    [.. newestFirst.Select(f => f.JobDisplayName).Distinct().Take(10)],
                                                    newestFirst[^1].FailedAt,
                                                    newestFirst[0].FailedAt,
                                                    ids));
        }

        return groups;
    }

    // An exception's text starts with its type and message; the stack trace after it differs for the same cause.
    private static string FirstLine(string exception)
    {
        var line = exception?.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "(no error text)";

        return line.Length > _maxErrorLength ? line[.._maxErrorLength] : line;
    }

    // Guids, times, long hexadecimal ids and numbers of nine digits or more. Shorter numbers are often error codes.
    [GeneratedRegex(@"[0-9a-fA-F]{8}-(?:[0-9a-fA-F]{4}-){3}[0-9a-fA-F]{12}|\d{4}-\d\d-\d\dT[\d:.]+Z?|\b(?=[0-9a-fA-F]*\d)[0-9a-fA-F]{16,}\b|\d{9,}")]
    private static partial Regex Variable();
}
